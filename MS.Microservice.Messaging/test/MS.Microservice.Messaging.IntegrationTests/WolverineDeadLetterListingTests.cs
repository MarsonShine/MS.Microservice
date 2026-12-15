using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MS.Microservice.Messaging.Wolverine;
using Npgsql;
using Weasel.Core.Migrations;
using global::Wolverine;
using global::Wolverine.Runtime;

namespace MS.Microservice.Messaging.IntegrationTests;

[Collection(MessagingRecoveryCollection.Name)]
public sealed class WolverineDeadLetterListingTests(MessagingRecoveryFixture fixture)
{
    [MessagingIntegrationTheory]
    [InlineData("wolverine")]
    [InlineData("ops_inbox")]
    public async Task ListPagesDistinctPendingMessagesFromNativeStorage(string schema)
    {
        var environment = await fixture.AllocateEnvironmentAsync("Wolverine");
        await VerifyAsync(environment.ConnectionString, schema);
    }

    internal static async Task VerifyAsync(string connectionString, string schema)
    {
        using var host = Host.CreateDefaultBuilder().UseWolverineMessaging<NativeProbeContext>(
            ProbeHost.Topology(twoConsumers: true), new WolverineMessagingOptions
            {
                Schema = schema,
                ConnectionString = connectionString,
                BrokerConnectionString = "amqp://localhost"
            }).Build();
        var storage = host.Services.GetRequiredService<IWolverineRuntime>().Storage;
        var migration = Path.GetTempFileName();
        try
        {
            await ((IDatabase)storage).WriteCreationScriptToFileAsync(migration);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(await File.ReadAllTextAsync(migration), connection);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            File.Delete(migration);
        }

        using var scope = host.Services.CreateScope();
        var failures = scope.ServiceProvider.GetRequiredService<IFailedMessageOperations>();
        var replaying = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var bothQueues = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var oneQueue = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var first = DateTimeOffset.UnixEpoch;
        var failure = new InvalidOperationException("test failure");
        await FailAsync(replaying, "primary", first, failure);
        Assert.Equal(ReplayResult.Accepted, await failures.ReplayAsync($"wolverine:{replaying:N}"));
        Assert.Equal(ReplayResult.InvalidState, await failures.ReplayAsync($"wolverine:{replaying:N}"));
        Assert.Equal(ReplayResult.NotFound, await failures.ReplayAsync($"wolverine:{Guid.NewGuid():N}"));
        await FailAsync(oneQueue, "secondary", first.AddMinutes(1), failure);
        await FailAsync(bothQueues, "secondary", first.AddMinutes(1), new FormatException("secondary failure"));
        await FailAsync(bothQueues, "primary", first.AddMinutes(1), failure);

        var head = Assert.Single(await failures.ListAsync(limit: 1));
        Assert.Equal(bothQueues, head.MessageId);
        Assert.Null(head.Consumer);
        Assert.Null(head.FailedAtUtc);
        var two = await failures.ListAsync(limit: 2);
        Assert.Equal([bothQueues, oneQueue], two.Select(message => message.MessageId));
        Assert.Equal("probe.changed", head.ContractName);
        Assert.Equal(1, head.ContractVersion);
        Assert.Equal("rabbitmq://queue/secondary", two[1].Consumer);
        Assert.Contains(nameof(InvalidOperationException), head.ErrorCode);
        Assert.Equal(ReplayResult.Accepted, await failures.ReplayAsync(head.FailureId));
        Assert.Equal(oneQueue, Assert.Single(await failures.ListAsync(limit: 2)).MessageId);
        await FailAsync(Guid.NewGuid(), "primary", null, null, "retired.v7");
        var retired = (await failures.ListAsync(limit: 2))[1];
        Assert.Equal("retired.v7", retired.ContractName);
        Assert.Equal(0, retired.ContractVersion);
        Assert.Equal("unknown", retired.ErrorCode);
        Assert.Equal(ReplayResult.InvalidState, await failures.ReplayAsync(retired.FailureId));
        var noError = Guid.NewGuid();
        await FailAsync(noError, "primary", null, null);
        var available = Assert.Single(await failures.ListAsync(), entry => entry.MessageId == noError);
        Assert.Equal("unknown", available.ErrorCode);
        Assert.Equal(ReplayResult.Accepted, await failures.ReplayAsync(available.FailureId));
        Assert.Equal(ReplayResult.InvalidState, await failures.ReplayAsync(available.FailureId));
        var mixed = Guid.NewGuid();
        await FailAsync(mixed, "primary", null, failure);
        await FailAsync(mixed, "secondary", null, failure, "retired.v7");
        Assert.Equal(ReplayResult.InvalidState, await failures.ReplayAsync($"wolverine:{mixed:N}"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => failures.ListAsync(2, new CancellationToken(true)));

        Task FailAsync(Guid id, string queue, DateTimeOffset? scheduledTime, Exception? error,
            string messageType = "probe.changed.v1") =>
            storage.Inbox.MoveToDeadLetterStorageAsync(new Envelope
            {
                Id = id,
                Destination = new Uri($"rabbitmq://queue/{queue}"),
                MessageType = messageType,
                ContentType = "application/json",
                Data = "{}"u8.ToArray(),
                ScheduledTime = scheduledTime
            }, error);
    }
}
