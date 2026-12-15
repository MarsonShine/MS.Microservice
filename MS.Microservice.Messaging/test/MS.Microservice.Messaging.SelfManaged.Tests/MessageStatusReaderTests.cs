using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MS.Microservice.Messaging.SelfManaged;
using Xunit;
using static MS.Microservice.Messaging.SelfManaged.Tests.UnitOfWorkTests;

namespace MS.Microservice.Messaging.SelfManaged.Tests;

public sealed class MessageStatusReaderTests
{
    [Fact]
    public async Task FindsBothSidesByIdWithoutReadingPayloadOrLeaseToken()
    {
        await using var connection = await OpenAsync();
        var capture = new CaptureReads();
        await using var database = new QueryContext(new DbContextOptionsBuilder<QueryContext>()
            .UseSqlite(connection).AddInterceptors(capture).Options);
        await database.Database.EnsureCreatedAsync();
        var message = Registry().Serialize(NewEvent());
        var other = Registry().Serialize(NewEvent());
        var now = new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc);
        var published = OutboxEntry.From(message, now);
        published.State = OutboxState.Published;
        published.CompletedAtUtc = now.AddSeconds(5);
        var pending = OutboxEntry.From(other, now);
        pending.AttemptCount = 2;
        pending.ErrorCode = "broker_unavailable";
        pending.NextAttemptAtUtc = now.AddSeconds(30);
        database.AddRange(published, pending, Inbox("z-last", InboxState.Failed), Inbox("a-first", InboxState.Processed));
        await database.SaveChangesAsync();

        var reader = new SelfManagedMessageStatusReader<QueryContext>(database);
        capture.Commands.Clear();
        var status = Assert.IsType<SelfManagedMessageStatus>(await reader.FindAsync(message.Id));
        Assert.Equal(message.Id, status.MessageId);
        Assert.Equal("Published", status.Outbox!.State);
        Assert.Equal(message.ContractName, status.Outbox.ContractName);
        Assert.Equal(new DateTimeOffset(now), status.Outbox.RecordedAtUtc);
        Assert.Equal(new DateTimeOffset(now.AddSeconds(5)), status.Outbox.CompletedAtUtc);
        Assert.Null(status.Outbox.NextAttemptAtUtc);
        Assert.Collection(status.Inbox,
            row =>
            {
                Assert.Equal("a-first", row.Consumer);
                Assert.Equal("Processed", row.State);
                Assert.Null(row.NextAttemptAtUtc);
            },
            row =>
            {
                Assert.Equal("z-last", row.Consumer);
                Assert.Equal("Failed", row.State);
                Assert.Equal(new DateTimeOffset(now.AddSeconds(10)), row.NextAttemptAtUtc);
            });
        Assert.Equal(2, capture.Commands.Count);
        Assert.All(capture.Commands, sql =>
        {
            Assert.DoesNotContain("Payload", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("LockToken", sql, StringComparison.OrdinalIgnoreCase);
        });

        var outboundOnly = Assert.IsType<SelfManagedMessageStatus>(await reader.FindAsync(other.Id));
        Assert.Empty(outboundOnly.Inbox);
        Assert.Equal(2, outboundOnly.Outbox!.FailureCount);
        Assert.Equal("broker_unavailable", outboundOnly.Outbox.ErrorCode);
        Assert.Equal(new DateTimeOffset(now.AddSeconds(30)), outboundOnly.Outbox.NextAttemptAtUtc);

        database.Remove(published);
        await database.SaveChangesAsync();
        var inboundOnly = Assert.IsType<SelfManagedMessageStatus>(await reader.FindAsync(message.Id));
        Assert.Null(inboundOnly.Outbox);
        Assert.Equal(2, inboundOnly.Inbox.Count);
        Assert.Null(await reader.FindAsync(Guid.NewGuid()));

        InboxEntry Inbox(string consumer, InboxState state) => new()
        {
            MessageId = message.Id,
            Consumer = consumer,
            ContractName = message.ContractName,
            ContractVersion = message.ContractVersion,
            OccurredAtUtc = message.OccurredAtUtc.UtcDateTime,
            Payload = message.Payload,
            State = state,
            ReceivedAtUtc = now.AddSeconds(2),
            CompletedAtUtc = state == InboxState.Processed ? now.AddSeconds(4) : null,
            NextAttemptAtUtc = now.AddSeconds(10),
            LockToken = Guid.NewGuid()
        };
    }

    private sealed class QueryContext(DbContextOptions<QueryContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddSelfManagedMessaging();
    }

    private sealed class CaptureReads : DbCommandInterceptor
    {
        internal List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
