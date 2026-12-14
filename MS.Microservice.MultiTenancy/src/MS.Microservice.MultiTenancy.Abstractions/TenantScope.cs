namespace MS.Microservice.MultiTenancy.Abstractions;

/// <summary>One authorized tenant per request or background DI scope.</summary>
public sealed class TenantScope
{
    // null permits the first binding. Empty marks a released lease and cannot be a tenant ID.
    private string? _tenantId;

    public string TenantId
    {
        get
        {
            var tenantId = Volatile.Read(ref _tenantId);
            return !string.IsNullOrEmpty(tenantId)
                ? tenantId
                : throw new InvalidOperationException("No authorized tenant is active.");
        }
    }

    /// <summary>The caller must authorize the tenant before opening the scope.</summary>
    public IDisposable Open(string authorizedTenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizedTenantId);
        if (Interlocked.CompareExchange(ref _tenantId, authorizedTenantId, null) is not null)
        {
            throw new InvalidOperationException("A service scope can bind only one tenant.");
        }
        return new Lease(this);
    }

    public string CacheScope(string businessScope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(businessScope);
        var tenant = TenantId;
        var composite = string.Concat(tenant.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", tenant, businessScope);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(composite)));
    }

    private sealed class Lease(TenantScope owner) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref owner._tenantId, string.Empty);
    }
}
