using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Messaging.SelfManaged;
using Xunit;
using static MS.Microservice.Messaging.SelfManaged.Tests.UnitOfWorkTests;

namespace MS.Microservice.Messaging.SelfManaged.Tests;

public sealed class ReplayTests
{
    [Theory]
    [InlineData("malformed-json")]
    [InlineData("unsupported-version")]
    [InlineData("wrong-event-id")]
    public async Task OutboxReplayPreservesInvalidFailureUntilItsEnvelopeCanBePublished(string failure)
    {
        await using var connection = await OpenAsync();
        var transport = new PublisherTests.Transport("confirmed");
        var services = new ServiceCollection();
        services.AddScoped(_ => new BusinessContext(connection));
        services.AddSingleton<IMessageTransport>(transport);
        services.AddSelfManagedMessaging<BusinessContext>(ReceiverTests.Topology());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BusinessContext>();
        await context.Database.EnsureCreatedAsync();
        var valid = Registry().Serialize(NewEvent());
        var invalid = failure switch
        {
            "malformed-json" => valid with { Payload = "{" },
            "unsupported-version" => valid with { ContractVersion = 2 },
            _ => valid with { Payload = Registry().Serialize(NewEvent()).Payload }
        };
        var failedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var row = OutboxEntry.From(invalid, failedAt);
        row.State = OutboxState.DeadLettered;
        row.AttemptCount = 4;
        row.ErrorCode = "original-failure";
        row.CompletedAtUtc = failedAt;
        context.Add(row);
        await context.SaveChangesAsync();

        var operations = scope.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
        var failureId = Assert.Single(await operations.ListAsync()).FailureId;
        Assert.Equal(ReplayResult.InvalidState, await operations.ReplayAsync(failureId));
        var stored = await context.Set<OutboxEntry>().AsNoTracking().SingleAsync();
        Assert.Equal(OutboxState.DeadLettered, stored.State);
        Assert.Equal(4, stored.AttemptCount);
        Assert.Equal("original-failure", stored.ErrorCode);
        Assert.Equal(failedAt, stored.CompletedAtUtc);
        Assert.Equal(failedAt, stored.NextAttemptAtUtc);
        Assert.Equal(invalid, stored.ToMessage());

        row.ContractVersion = valid.ContractVersion;
        row.Payload = valid.Payload;
        await context.SaveChangesAsync();
        Assert.Equal(ReplayResult.Accepted, await operations.ReplayAsync(failureId));
        Assert.Equal(ReplayResult.InvalidState, await operations.ReplayAsync(failureId));
        var publisher = scope.ServiceProvider.GetRequiredService<SelfManagedPublisher<BusinessContext>>();
        Assert.Equal(1, await publisher.PublishBatchAsync(default));
        Assert.Equal(valid.Id, Assert.Single(transport.Messages).Id);
        Assert.Equal(valid.Payload, transport.Messages[0].Payload);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OutboxReplayCannotResetARecordReplayedOrEditedSinceValidation(bool competingReplay)
    {
        await using var connection = await OpenAsync();
        var beforeUpdate = new BeforeUpdate();
        var services = new ServiceCollection();
        services.AddDbContext<ReplayContext>(options => options.UseSqlite(connection).AddInterceptors(beforeUpdate));
        services.AddSelfManagedMessaging<ReplayContext>(ReceiverTests.Topology());
        await using var provider = services.BuildServiceProvider();
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var context = first.ServiceProvider.GetRequiredService<ReplayContext>();
        var competing = second.ServiceProvider.GetRequiredService<ReplayContext>();
        await context.Database.EnsureCreatedAsync();
        var valid = Registry().Serialize(NewEvent());
        var row = OutboxEntry.From(valid, DateTime.UtcNow);
        row.State = OutboxState.DeadLettered;
        context.Add(row);
        await context.SaveChangesAsync();
        var operations = first.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
        var failureId = Assert.Single(await operations.ListAsync()).FailureId;

        beforeUpdate.Action = async () =>
        {
            if (competingReplay)
            {
                var other = second.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
                Assert.Equal(ReplayResult.Accepted, await other.ReplayAsync(failureId));
            }
            else
            {
                await competing.Set<OutboxEntry>().ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Payload, "{"));
            }
        };
        Assert.Equal(ReplayResult.InvalidState, await operations.ReplayAsync(failureId));
        var stored = await competing.Set<OutboxEntry>().AsNoTracking().SingleAsync();
        Assert.Equal(competingReplay ? OutboxState.Pending : OutboxState.DeadLettered, stored.State);
        Assert.Equal(competingReplay ? valid.Payload : "{", stored.Payload);
    }

    private sealed class ReplayContext(DbContextOptions<ReplayContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddSelfManagedMessaging();
    }

    private sealed class BeforeUpdate : DbCommandInterceptor
    {
        internal Func<Task>? Action
        {
            get; set;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Action is { } action && command.CommandText.StartsWith("UPDATE ", StringComparison.Ordinal))
            {
                Action = null;
                await action();
            }
            return result;
        }
    }

    [Fact]
    public async Task ListMergesFailureTimesAndPreservesSourceIdentityAtTheLimit()
    {
        await using var connection = await OpenAsync();
        var services = new ServiceCollection();
        services.AddScoped(_ => new BusinessContext(connection));
        services.AddSelfManagedMessaging<BusinessContext>(ReceiverTests.Topology());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<BusinessContext>();
        await context.Database.EnsureCreatedAsync();
        var message = Registry().Serialize(NewEvent());
        var time = message.OccurredAtUtc.UtcDateTime;
        var outgoing = OutboxEntry.From(message, time);
        outgoing.State = OutboxState.DeadLettered;
        const string consumer = "audit:%消息";
        var incoming = new InboxEntry
        {
            MessageId = message.Id,
            ContractName = message.ContractName,
            ContractVersion = message.ContractVersion,
            Consumer = consumer,
            State = InboxState.DeadLettered,
            ReceivedAtUtc = time.AddHours(-1),
            CompletedAtUtc = time,
            ErrorCode = "handler"
        };
        context.AddRange(outgoing, incoming);
        await context.SaveChangesAsync();
        var failures = scope.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
        var expectedOut = new FailedMessage($"outbox:{message.Id:N}", message.Id, message.ContractName,
            message.ContractVersion, null, message.OccurredAtUtc, "unknown");
        var expectedIn = new FailedMessage($"inbox:{message.Id:N}:{Uri.EscapeDataString(consumer)}", message.Id,
            message.ContractName, message.ContractVersion, consumer, message.OccurredAtUtc, "handler");
        Assert.Equal(expectedOut, Assert.Single(await failures.ListAsync(1)));
        Assert.Equal(new[] { expectedOut, expectedIn }, await failures.ListAsync(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayAtomicallyRequeuesInbox_WithTheOriginalIdentity(bool existingPublication)
    {
        await using var connection = await OpenAsync();
        var services = new ServiceCollection();
        services.AddScoped(_ => new BusinessContext(connection));
        services.AddSelfManagedMessaging<BusinessContext>(ReceiverTests.Topology());
        await using var provider = services.BuildServiceProvider();
        var message = Registry().Serialize(NewEvent());
        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<BusinessContext>();
            await context.Database.EnsureCreatedAsync();
            var store = scope.ServiceProvider.GetRequiredService<InboxStore<BusinessContext>>();
            var token = Guid.NewGuid();
            var claim = await store.AcquireAsync(message, "audit", token, default);
            await store.FailAsync(claim.Entry, token, "permanent", true, default);
            if (existingPublication)
            {
                var original = OutboxEntry.From(message, DateTime.UtcNow);
                original.State = OutboxState.Publishing;
                original.LockToken = Guid.NewGuid();
                original.LockedUntilUtc = DateTime.UtcNow.AddMinutes(1);
                context.Add(original);
                await context.SaveChangesAsync();
            }
        }
        await using (var scope = provider.CreateAsyncScope())
        {
            var operations = scope.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
            var failure = Assert.Single(await operations.ListAsync());
            Assert.Equal(message.Id, failure.MessageId);
            Assert.Equal(ReplayResult.Accepted, await operations.ReplayAsync(failure.FailureId));
            var context = scope.ServiceProvider.GetRequiredService<BusinessContext>();
            var replay = await context.Set<OutboxEntry>().AsNoTracking().SingleAsync();
            Assert.Equal(message, replay.ToMessage());
            Assert.Null(replay.LockToken);
            Assert.Equal(OutboxState.Pending, replay.State);
        }
        Assert.Equal(DeliveryResult.Acknowledge,
            await provider.GetRequiredService<IMessageReceiver>().ReceiveAsync(message, "audit", default));
        await using var check = provider.CreateAsyncScope();
        Assert.Equal(ReplayResult.InvalidState,
            await check.ServiceProvider.GetRequiredService<IFailedMessageOperations>().ReplayAsync($"inbox:{message.Id:N}:audit"));
        Assert.Single(await check.ServiceProvider.GetRequiredService<BusinessContext>().Set<BusinessRow>().ToListAsync());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("outbox:invalid")]
    [InlineData("unsupported:00000000000000000000000000000001")]
    public async Task InvalidFailureIdsDoNotMutateStorage(string id)
    {
        await using var connection = await OpenAsync();
        var services = new ServiceCollection();
        services.AddScoped(_ => new BusinessContext(connection));
        services.AddSelfManagedMessaging<BusinessContext>(ReceiverTests.Topology());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var operations = scope.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
        Assert.Equal(ReplayResult.NotFound, await operations.ReplayAsync(id));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => operations.ListAsync(0));
    }
}
