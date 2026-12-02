using Microsoft.EntityFrameworkCore;

namespace MS.Microservice.Messaging.SelfManaged;

/// <summary>The current Outbox row and the current Inbox rows for one message.</summary>
public sealed record SelfManagedMessageStatus(Guid MessageId, SelfManagedMessageRecord? Outbox,
    IReadOnlyList<SelfManagedMessageRecord> Inbox);

/// <summary>A persisted state with metadata only. Consumer is set on Inbox records.</summary>
public sealed record SelfManagedMessageRecord(string? Consumer, string ContractName, int ContractVersion, string State,
    int FailureCount, string? ErrorCode, DateTimeOffset RecordedAtUtc, DateTimeOffset? CompletedAtUtc,
    DateTimeOffset? NextAttemptAtUtc);

/// <summary>Reads current SelfManaged message records without loading their bodies or lease tokens.</summary>
public sealed class SelfManagedMessageStatusReader<TContext>(TContext context) where TContext : DbContext
{
    public async Task<SelfManagedMessageStatus?> FindAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        var outbox = await context.Set<OutboxEntry>().AsNoTracking().Where(entry => entry.Id == messageId)
            .Select(entry => new SelfManagedMessageRecord(null, entry.ContractName, entry.ContractVersion, entry.State.ToString(),
                entry.AttemptCount, entry.ErrorCode, Utc(entry.CreatedAtUtc), UtcOrNull(entry.CompletedAtUtc),
                entry.State == OutboxState.Pending ? Utc(entry.NextAttemptAtUtc) : null))
            .SingleOrDefaultAsync(cancellationToken);
        var inbox = await context.Set<InboxEntry>().AsNoTracking().Where(entry => entry.MessageId == messageId)
            .OrderBy(entry => entry.Consumer)
            .Select(entry => new SelfManagedMessageRecord(entry.Consumer, entry.ContractName, entry.ContractVersion, entry.State.ToString(),
                entry.AttemptCount, entry.ErrorCode, Utc(entry.ReceivedAtUtc), UtcOrNull(entry.CompletedAtUtc),
                entry.State == InboxState.Failed ? Utc(entry.NextAttemptAtUtc) : null))
            .ToArrayAsync(cancellationToken);
        return outbox is null && inbox.Length == 0 ? null : new SelfManagedMessageStatus(messageId, outbox, inbox);
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    private static DateTimeOffset? UtcOrNull(DateTime? value) => value.HasValue ? Utc(value.Value) : null;
}
