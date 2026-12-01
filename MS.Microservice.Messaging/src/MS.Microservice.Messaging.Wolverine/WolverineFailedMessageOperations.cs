using Microsoft.Extensions.Logging;
using Npgsql;
using global::Wolverine.Persistence.Durability.DeadLetterManagement;
using global::Wolverine.RDBMS;
using global::Wolverine.Runtime;
using Columns = global::Wolverine.RDBMS.DatabaseConstants;

namespace MS.Microservice.Messaging.Wolverine;

internal sealed class WolverineFailedMessageOperations(IWolverineRuntime runtime, MessageTopology topology,
    ILogger<WolverineFailedMessageOperations> logger) : IFailedMessageOperations
{
    public async Task<IReadOnlyList<FailedMessage>> ListAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        cancellationToken.ThrowIfCancellationRequested();
        var (source, table) = GetDeadLettersTable();
        // Native QueryAsync limits delivery rows before the adapter can exclude replays or combine destinations.
        await using var command = source.CreateCommand($"""
            SELECT {Columns.Id}, {Columns.MessageType},
                   CASE WHEN destinations = 1 THEN {Columns.ReceivedAt} END, {Columns.ExceptionType}
            FROM (
                SELECT DISTINCT ON ({Columns.Id})
                       {Columns.Id}, {Columns.MessageType}, {Columns.ReceivedAt}, {Columns.ExceptionType}, {Columns.ExecutionTime},
                       count(*) OVER (PARTITION BY {Columns.Id}) AS destinations
                FROM {table}
                WHERE {Columns.Replayable} IS FALSE
                ORDER BY {Columns.Id}, {Columns.ExecutionTime} NULLS LAST, {Columns.ReceivedAt}
            ) AS pending
            ORDER BY {Columns.ExecutionTime} NULLS LAST, {Columns.Id}
            LIMIT @limit
            """);
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var failures = new List<FailedMessage>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetGuid(0);
            var messageType = reader.GetString(1);
            var contract = topology.Registry.Contracts.FirstOrDefault(x => MessageRoutingKey.Format(x.Name, x.Version) == messageType);
            failures.Add(new FailedMessage($"wolverine:{id:N}", id, contract?.Name ?? messageType, contract?.Version ?? 0,
                reader.IsDBNull(2) ? null : reader.GetString(2), null, reader.IsDBNull(3) ? "unknown" : reader.GetString(3)));
        }
        return failures;
    }

    public async Task<ReplayResult> ReplayAsync(string failureId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureId);
        if (!failureId.StartsWith("wolverine:", StringComparison.Ordinal)
            || !Guid.TryParseExact(failureId[10..], "N", out var id))
        {
            return ReplayResult.NotFound;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (await CanReplayAsync(id, cancellationToken) is not bool eligible)
        {
            return ReplayResult.NotFound;
        }
        if (!eligible)
        {
            return ReplayResult.InvalidState;
        }
        await runtime.Storage.DeadLetters.ReplayAsync(new DeadLetterEnvelopeQuery([id]), cancellationToken);
        logger.LogInformation("Native message replay accepted for {MessageId}", id);
        return ReplayResult.Accepted;
    }

    private async Task<bool?> CanReplayAsync(Guid id, CancellationToken cancellationToken)
    {
        var (source, table) = GetDeadLettersTable();
        await using var command = source.CreateCommand($"""
            SELECT bool_or({Columns.Replayable} IS FALSE) AND bool_and({Columns.MessageType} = ANY(@aliases))
            FROM {table}
            WHERE {Columns.Id} = @id
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("aliases", topology.Registry.Contracts
            .Select(contract => MessageRoutingKey.Format(contract.Name, contract.Version)).ToArray());
        // A PostgreSQL aggregate over no rows is NULL: no failure exists for this logical Id.
        return await command.ExecuteScalarAsync(cancellationToken) as bool?;
    }

    private (NpgsqlDataSource Source, string Table) GetDeadLettersTable()
    {
        if (runtime.Storage is not IMessageDatabase database || database.DataSource is not NpgsqlDataSource source)
        {
            throw new InvalidOperationException("Wolverine failure operations require the configured PostgreSQL message store.");
        }
        using var identifiers = new NpgsqlCommandBuilder();
        return (source, $"{identifiers.QuoteIdentifier(database.SchemaName)}.{Columns.DeadLetterTable}");
    }
}
