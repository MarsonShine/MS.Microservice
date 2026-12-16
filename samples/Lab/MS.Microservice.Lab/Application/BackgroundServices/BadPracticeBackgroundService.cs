namespace MS.Microservice.Lab.Application.BackgroundServices;

[Obsolete("Use HighPerformanceBackgroundService for periodically scoped work.")]
public class BadPracticeBackgroundService : BackgroundService
{
    public BadPracticeBackgroundService(IServiceProvider service, ILogger<BadPracticeBackgroundService> logger)
    {
        Services = service;
    }

    public IServiceProvider Services
    {
        get;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await using var scope = Services.CreateAsyncScope();
        }
    }
}
