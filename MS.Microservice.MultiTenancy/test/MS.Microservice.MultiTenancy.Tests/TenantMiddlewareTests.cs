using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.MultiTenancy.Abstractions;
using MS.Microservice.MultiTenancy.AspNetCore;
using Xunit;

namespace MS.Microservice.MultiTenancy.Tests;

public sealed class TenantMiddlewareTests
{
    [Theory]
    [InlineData(false, "north", null, 401)]
    [InlineData(true, null, null, 403)]
    [InlineData(true, "unknown", null, 403)]
    [InlineData(true, "west", null, 403)]
    [InlineData(true, "north", "west", 400)]
    [InlineData(true, "north", "north", 200)]
    [InlineData(true, null, "north", 200)]
    public async Task ProtectedRequestsUseOnlyTheAuthorizedDirectory(bool authenticated, string? header, string? query, int expected)
    {
        await using var services = Services();
        await using var request = services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = request.ServiceProvider };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new TenantRequired()), "notes"));
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "u1")], authenticated ? "test" : null));
        if (header is not null)
        {
            http.Request.Headers["X-Tenant-Id"] = header;
        }
        if (query is not null)
        {
            http.Request.QueryString = new QueryString("?tenant=" + query);
        }
        var scope = request.ServiceProvider.GetRequiredService<TenantScope>();
        var called = false;
        var middleware = new TenantMiddleware(_ =>
        {
            Assert.Equal("north", scope.TenantId);
            called = true;
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(http, services.GetRequiredService<TenantDirectory>());
        Assert.Equal(expected, http.Response.StatusCode);
        Assert.Equal(expected == 200, called);
        Assert.Throws<InvalidOperationException>(() => scope.TenantId);
    }

    [Fact]
    public async Task SameSubjectFromAnotherIssuerCannotUseTheDirectory()
    {
        await using var services = Services();
        var http = new DefaultHttpContext();
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new TenantRequired()), "notes"));
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "u1", ClaimValueTypes.String, "other-issuer")], "test"));
        http.Request.Headers["X-Tenant-Id"] = "north";
        await new TenantMiddleware(_ => throw new InvalidOperationException("Unexpected authorization."))
            .InvokeAsync(http, services.GetRequiredService<TenantDirectory>());
        Assert.Equal(403, http.Response.StatusCode);
    }

    [Fact]
    public async Task UnmarkedEndpointsHaveNoTenantAndJobsDoNotShareOrLeakBindings()
    {
        await using var services = Services();
        await using var request = services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = request.ServiceProvider };
        await new TenantMiddleware(context =>
        {
            Assert.Throws<InvalidOperationException>(() => context.RequestServices.GetRequiredService<TenantScope>().TenantId);
            return Task.CompletedTask;
        }).InvokeAsync(http, services.GetRequiredService<TenantDirectory>());
        var runner = services.GetRequiredService<TenantJobRunner>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entrants = 0;
        async Task<TenantScope> Verify(string tenant)
        {
            return await runner.RunAsync(tenant, async (provider, _) =>
            {
                var scope = provider.GetRequiredService<TenantScope>();
                if (Interlocked.Increment(ref entrants) == 2)
                {
                    ready.SetResult();
                }
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(tenant, scope.TenantId);
                return scope;
            });
        }
        var scopes = await Task.WhenAll(Verify("north"), Verify("west"));
        Assert.All(scopes, scope => Assert.Throws<InvalidOperationException>(() => scope.TenantId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync("missing", (_, _) => Task.FromResult(1)));
    }

    [Fact]
    public async Task ConcurrentBindingsOnASharedScopeGrantOneLeaseForItsLifetime()
    {
        var scope = new TenantScope();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(0, 32).Select(async index =>
        {
            var tenant = $"tenant-{index}";
            await start.Task;
            IDisposable? lease = null;
            try
            {
                lease = scope.Open(tenant);
            }
            catch (InvalidOperationException)
            {
                // Losing contenders cannot change the tenant bound by the winner.
            }
            return (tenant, lease);
        }).ToArray();

        start.SetResult();
        var results = await Task.WhenAll(attempts);
        var winner = Assert.Single(results, result => result.lease is not null);
        Assert.Equal(winner.tenant, scope.TenantId);
        winner.lease!.Dispose();
        Assert.Throws<InvalidOperationException>(() => scope.TenantId);
        Assert.Throws<InvalidOperationException>(() => scope.Open("later"));
    }

    private static ServiceProvider Services() => new ServiceCollection().AddTenantResolution(directory =>
    {
        directory.SubjectIssuer = ClaimsIdentity.DefaultIssuer;
        directory.Members.Add("north", ["u1"]);
        directory.Members.Add("west", ["u2"]);
    }).BuildServiceProvider();
}
