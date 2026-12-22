using Npgsql;

namespace MS.Microservice.AI.AgentHarness.PostgreSql;

/// <summary>由独立的迁移命令调用。业务运行账号无需建表权限。</summary>
public sealed class AgentDatabaseMigrator(NpgsqlDataSource source)
{
    public async Task MigrateAsync(CancellationToken token = default)
    {
        await using var command = source.CreateCommand("""
            CREATE SCHEMA IF NOT EXISTS agent_harness;
            CREATE TABLE IF NOT EXISTS agent_harness.runs (
                run_key text PRIMARY KEY,
                version bigint NOT NULL CHECK (version > 0),
                payload text,
                expires_at timestamptz
            );
            CREATE TABLE IF NOT EXISTS agent_harness.events (
                run_key text NOT NULL REFERENCES agent_harness.runs(run_key),
                version bigint NOT NULL,
                summary text NOT NULL,
                PRIMARY KEY (run_key, version)
            );
            CREATE INDEX IF NOT EXISTS agent_harness_expiry ON agent_harness.runs(expires_at)
                WHERE expires_at IS NOT NULL AND payload IS NOT NULL;
            """);
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    /// <summary>只清理过期的私有快照。保留请求键和审计摘要，避免迟到的启动请求重复执行已完成的任务。</summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken token = default)
    {
        await using var command = source.CreateCommand("""
            UPDATE agent_harness.runs SET payload = NULL
            WHERE expires_at <= CURRENT_TIMESTAMP AND payload IS NOT NULL
            """);
        return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
}
