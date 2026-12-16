using MS.Microservice.Domain.Services.Interfaces;

namespace MS.Microservice.Lab.Application.BackgroundServices;

public class HighPerformanceBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<HighPerformanceBackgroundService> _logger;
    private readonly CancellationToken _shutdown;

    public HighPerformanceBackgroundService(
        IServiceProvider serviceProvider,
        ILogger<HighPerformanceBackgroundService> logger,
        IHostApplicationLifetime applicationLifetime)
    {
        _services = serviceProvider;
        _logger = logger;
        _shutdown = applicationLifetime.ApplicationStopping;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _shutdown);
#if DEBUG
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
#else
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
#endif
        try
        {
            do
            {
                stop.Token.ThrowIfCancellationRequested();
                try
                {
                    await using var scope = _services.CreateAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<IUserDomainService>();
                    await service.FindAsync(string.Empty, stop.Token);
                }
                catch (Exception error) when (!stop.IsCancellationRequested)
                {
                    _logger.LogError(error, "后台作业执行失败");
                }
            }
            while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Shutdown cancels both the in-flight operation and the next tick.
        }
    }
}
