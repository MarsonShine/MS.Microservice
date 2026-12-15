using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.MultiTenancy.Abstractions;

namespace MS.Microservice.MultiTenancy.AspNetCore;

public sealed class TenantRequired;

public sealed class TenantDirectory
{
    /// <summary>Tenant identifiers and allowed NameIdentifier subjects from the host's trusted authentication scheme.</summary>
    public Dictionary<string, string[]> Members { get; } = new(StringComparer.Ordinal);
    public string SubjectIssuer { get; set; } = "";
    public bool TraceTenantId
    {
        get; set;
    }
}

public static class TenantResolution
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddTenantResolution(Action<TenantDirectory> configure)
        {
            var directory = new TenantDirectory();
            configure(directory);
            services.AddSingleton(directory);
            services.AddSingleton<TenantJobRunner>();
            return services.AddScoped<TenantScope>();
        }
    }

    extension(IApplicationBuilder app)
    {
        public IApplicationBuilder UseTenantResolution() => app.UseMiddleware<TenantMiddleware>();
    }
}

public sealed class TenantMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, TenantDirectory directory)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<TenantRequired>() is null)
        {
            await next(http);
            return;
        }
        var identity = http.User.Identities.FirstOrDefault(identity => identity.IsAuthenticated);
        if (identity is null)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var header = http.Request.Headers["X-Tenant-Id"];
        var query = http.Request.Query["tenant"];
        if (header.Count > 1 || query.Count > 1 || (header.Count == 1 && query.Count == 1 && header[0] != query[0]))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var subjectClaim = identity.FindFirst(ClaimTypes.NameIdentifier);
        var subject = subjectClaim?.Issuer == directory.SubjectIssuer ? subjectClaim.Value : null;
        var tenant = header.Count == 1 ? header[0] : query.Count == 1 ? query[0] : null;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(tenant) ||
            !directory.Members.TryGetValue(tenant, out var members) || !members.Contains(subject, StringComparer.Ordinal))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var lease = http.RequestServices.GetRequiredService<TenantScope>().Open(tenant);
        if (directory.TraceTenantId)
        {
            Activity.Current?.SetTag("tenant.id", tenant);
        }
        await next(http);
    }
}
