using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace MS.Microservice.HealthChecks.Redis;

public static class RedisHealthChecks
{
    public const string DefaultName = "redis";
    public const string ReadinessTag = "ready";

    extension(IHealthChecksBuilder builder)
    {
        public IHealthChecksBuilder AddRedisHealthCheck(string name = DefaultName)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            builder.Services.TryAddSingleton<RegisteredRedisHealthCheck>();
            return builder.AddCheck<RegisteredRedisHealthCheck>(name, HealthStatus.Unhealthy,
                [ReadinessTag], TimeSpan.FromSeconds(5));
        }
    }

    private sealed class RegisteredRedisHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
    {
        private readonly Lock _gate = new();
        private Task<HealthCheckResult>? _inFlight;

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task<HealthCheckResult> probe;
            lock (_gate)
            {
                if (_inFlight is null || _inFlight.IsCompleted)
                {
                    // A synchronous DI factory can block before PingAsync returns a task.
                    _inFlight = Task.Run(ProbeAsync);
                }
                probe = _inFlight;
            }
            var result = await probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }

        private async Task<HealthCheckResult> ProbeAsync()
        {
            try
            {
                // A canceled health request may dispose its scope before the factory returns.
                await using var scope = scopes.CreateAsyncScope();
                var connection = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>();
                await connection.GetDatabase().PingAsync().ConfigureAwait(false);
                return HealthCheckResult.Healthy();
            }
            catch (Exception)
            {
                return RedisHealthCheck.PingFailed();
            }
        }
    }
}

public sealed class RedisHealthCheck(IConnectionMultiplexer connection) : IHealthCheck
{
    private readonly IConnectionMultiplexer _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await _connection.GetDatabase().PingAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return HealthCheckResult.Healthy();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return PingFailed();
        }
    }

    internal static HealthCheckResult PingFailed() => HealthCheckResult.Unhealthy("Redis PING failed.");
}
