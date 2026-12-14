using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.MultiTenancy.Abstractions;

namespace MS.Microservice.MultiTenancy.AspNetCore;

/// <summary>Runs work from trusted job metadata in an independent service scope.</summary>
public sealed class TenantJobRunner(IServiceScopeFactory scopes, TenantDirectory directory)
{
    public async Task<T> RunAsync<T>(string tenantId, Func<IServiceProvider, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        if (!directory.Members.ContainsKey(tenantId))
        {
            throw new InvalidOperationException("The job tenant is unknown.");
        }
        await using var scope = scopes.CreateAsyncScope();
        using var binding = scope.ServiceProvider.GetRequiredService<TenantScope>().Open(tenantId);
        return await work(scope.ServiceProvider, cancellationToken);
    }
}
