using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.BackgroundServices;
using NSubstitute;
using Xunit;

namespace MS.Microservice.Lab.Tests;

public class BackgroundServiceLifecycleTests
{
    [Fact]
    public async Task HostStopsAndAwaitsTheActiveWorker()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = Substitute.For<IUserDomainService>();
        service.FindAsync(string.Empty, Arg.Any<CancellationToken>()).Returns(call => Work(call.Arg<CancellationToken>()));
        await using var provider = new ServiceCollection().AddScoped(_ => service).BuildServiceProvider();
        using var worker = new HighPerformanceBackgroundService(provider,
            NullLogger<HighPerformanceBackgroundService>.Instance, Substitute.For<IHostApplicationLifetime>());
        Assert.False(started.Task.IsCompleted);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await worker.StartAsync(timeout.Token);
        await started.Task.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);
        Assert.True(stopped.Task.IsCompletedSuccessfully);
        await service.Received(1).FindAsync(string.Empty, Arg.Any<CancellationToken>());

        async Task<User?> Work(CancellationToken token)
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return null;
            }
            finally
            {
                stopped.TrySetResult();
            }
        }
    }
}
