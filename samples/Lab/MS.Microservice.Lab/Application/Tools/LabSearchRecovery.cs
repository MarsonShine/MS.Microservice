using MS.Microservice.Lab.Persistence.Tools;

namespace MS.Microservice.Lab.Application.Tools;

internal sealed class LabSearchRecovery(LabSearchProjection projection, ILogger<LabSearchRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            try
            {
                await projection.RecoverPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Lab search recovery will retry the pending catalog changes.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
