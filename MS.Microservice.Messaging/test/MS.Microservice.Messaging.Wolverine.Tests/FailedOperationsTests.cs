using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using global::Wolverine.Runtime;
using Xunit;

namespace MS.Microservice.Messaging.Wolverine.Tests;

public sealed class FailedOperationsTests
{
    [Theory]
    [InlineData("selfmanaged:outbox:123")]
    [InlineData("wolverine:not-an-id")]
    [InlineData("wolverine:00000000-0000-0000-0000-000000000001")]
    public async Task ReplayRejectsInvalidProviderIdentitiesBeforeOpeningStorage(string failureId)
    {
        var runtime = Substitute.For<IWolverineRuntime>();
        var operations = new WolverineFailedMessageOperations(runtime, RegistrationTests.Topology(),
            NullLogger<WolverineFailedMessageOperations>.Instance);
        Assert.Equal(ReplayResult.NotFound, await operations.ReplayAsync(failureId));
        _ = runtime.DidNotReceive().Storage;
    }

    [Fact]
    public async Task CanceledRequestsDoNotOpenStorage()
    {
        var runtime = Substitute.For<IWolverineRuntime>();
        var operations = new WolverineFailedMessageOperations(runtime, RegistrationTests.Topology(),
            NullLogger<WolverineFailedMessageOperations>.Instance);
        var canceled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operations.ListAsync(1, canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operations.ReplayAsync($"wolverine:{Guid.NewGuid():N}", canceled));
        _ = runtime.DidNotReceive().Storage;
    }
}
