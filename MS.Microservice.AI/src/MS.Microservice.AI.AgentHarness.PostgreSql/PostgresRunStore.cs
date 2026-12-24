using System.Collections.Immutable;
using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace MS.Microservice.AI.AgentHarness.PostgreSql;

/// <summary>复用宿主管理的连接池。每次提交只占用一次数据库往返，业务工具在提交完成后才会执行。</summary>
public sealed class PostgresRunStore(NpgsqlDataSource source) : IRunStore
{
    public async ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token)
    {
        await using var command = source.CreateCommand("""
            SELECT version, payload, expires_at, workflow_version, checkpoint
            FROM agent_harness.runs WHERE run_key = $1 AND payload IS NOT NULL
            """);
        command.Parameters.AddWithValue(key.StorageId());
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false))
        {
            return null;
        }

        return new StoredRun(reader.GetInt64(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    /// <summary>在版本匹配时，将任务快照和事件一起提交到 PostgreSQL。</summary>
    /// <remarks>版本冲突时返回 false。请先结束外层事务，否则会抛出 <see cref="InvalidOperationException"/>。</remarks>
    public async ValueTask<bool> TryCommitAsync(RunKey key, long expectedVersion, StoredRun next,
        RunEvent entry, CancellationToken token)
    {
        // Npgsql 默认加入当前事务。若等到下单后才回滚，订单已经生效，记录操作键的快照却会消失。
        if (System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("运行快照和事件必须在调用方事务之外提交。");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(next.WorkflowVersion);
        if (next.Version != checked(expectedVersion + 1) || entry.Version != next.Version)
        {
            throw new ArgumentException("快照与事件必须同时递增一个版本。");
        }

        // 只有成功更新快照的请求才能追加事件。把两次写入放在同一条 SQL 里，事件插入失败时快照也会回滚。
        var change = expectedVersion == 0
            ? """
              INSERT INTO agent_harness.runs(run_key, version, payload, expires_at, workflow_version, checkpoint)
              VALUES ($1, $2, $3, $4, $6, $7) ON CONFLICT DO NOTHING
              """
            : """
              UPDATE agent_harness.runs SET version = $2, payload = $3, expires_at = $4, checkpoint = $7
              WHERE run_key = $1 AND version = $8 AND workflow_version = $6 AND payload IS NOT NULL
              """;
        await using var command = source.CreateCommand($"""
            WITH saved AS ({change} RETURNING run_key, version)
            INSERT INTO agent_harness.events(run_key, version, summary)
            SELECT run_key, version, $5 FROM saved
            """);
        command.Parameters.AddWithValue(key.StorageId());
        command.Parameters.AddWithValue(next.Version);
        command.Parameters.AddWithValue(next.Payload);
        command.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, (object?)next.ExpiresAt ?? DBNull.Value);
        command.Parameters.AddWithValue(JsonSerializer.Serialize(entry));
        command.Parameters.AddWithValue(next.WorkflowVersion);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)next.Checkpoint ?? DBNull.Value);
        if (expectedVersion > 0)
        {
            command.Parameters.AddWithValue(expectedVersion);
        }

        return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
    }

    public async ValueTask<ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key, long throughVersion, CancellationToken token)
    {
        await using var command = source.CreateCommand("""
            SELECT summary FROM agent_harness.events
            WHERE run_key = $1 AND version <= $2 ORDER BY version
            """);
        command.Parameters.AddWithValue(key.StorageId());
        command.Parameters.AddWithValue(throughVersion);
        await using var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        var events = ImmutableArray.CreateBuilder<RunEvent>();
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            events.Add(JsonSerializer.Deserialize<RunEvent>(reader.GetString(0))
                ?? throw new InvalidDataException("无法识别运行事件。"));
        }

        return events.ToImmutable();
    }
}
