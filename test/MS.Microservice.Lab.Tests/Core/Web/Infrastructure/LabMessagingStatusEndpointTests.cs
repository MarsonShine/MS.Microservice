using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.Lab.Hosting;
using MS.Microservice.Messaging;
using MS.Microservice.Messaging.SelfManaged;
using MS.Microservice.Reference.Application;
using MS.Microservice.Reference.Domain;
using MS.Microservice.Reference.Persistence;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public sealed class LabMessagingStatusEndpointTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyMessageOperatorsCanReadPersistedStatus(bool apiVersioning)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var app = CreateApp(enabled: true, provider: "SelfManaged", connection, apiVersioning);
        await app.StartAsync();
        var messageId = Guid.NewGuid();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            await services.GetRequiredService<SelfManagedReferenceDbContext>().Database.EnsureCreatedAsync();
            var publisher = services.GetRequiredService<IIntegrationEventPublisher>();
            await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(token =>
                publisher.EnqueueAsync(new UserProfileChangedV1(messageId, DateTimeOffset.UtcNow, Guid.NewGuid(),
                    1, ProfileActions.Created, "test-issuer", "test-actor"), token).AsTask());
        }

        using var client = app.GetTestClient();
        const string audit = "/lab/messaging/audit";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(audit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsAsync(client, audit, "reader")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsAsync(client, $"{audit}?profileId={Guid.NewGuid()}", "reader")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsAsync(client, audit, "operator")).StatusCode);

        var path = $"/lab/messaging/messages/{messageId}";
        using var anonymous = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var reader = await GetAsAsync(client, path, "reader");
        Assert.Equal(HttpStatusCode.Forbidden, reader.StatusCode);

        using var found = await GetAsAsync(client, path, "operator");
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var status = await found.Content.ReadFromJsonAsync<SelfManagedMessageStatus>();
        Assert.NotNull(status);
        Assert.Equal(messageId, status.MessageId);
        Assert.NotNull(status.Outbox);
        Assert.Equal("Pending", status.Outbox.State);
        Assert.Empty(status.Inbox);

        using var missing = await GetAsAsync(client, $"/lab/messaging/messages/{Guid.NewGuid()}", "operator");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData(false, "SelfManaged")]
    [InlineData(true, "Wolverine")]
    public async Task StatusRouteIsOnlyMappedForEnabledSelfManagedLessons(bool enabled, string provider)
    {
        await using var app = CreateApp(enabled, provider);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync($"/lab/messaging/messages/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static WebApplication CreateApp(bool enabled, string provider, SqliteConnection? connection = null,
        bool apiVersioning = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Http:ApiVersioning:Enabled"] = apiVersioning.ToString(),
            ["LabMessaging:Enabled"] = enabled.ToString(),
            ["Messaging:Provider"] = provider,
            ["ConnectionStrings:LabMessagingDatabase"] = "Host=localhost;Database=lab_messaging;Username=test;Password=test",
            ["Messaging:RabbitMQ:ConnectionString"] = "amqp://test:test@localhost:5672"
        });
        LabApiVersionConvention.Register(builder);
        LabMessaging.Configure(builder, _ => { });
        builder.Services.RemoveAll<IHostedService>();
        if (connection is not null)
        {
            builder.Services.RemoveAll<IDbContextOptionsConfiguration<SelfManagedReferenceDbContext>>();
            builder.Services.ConfigureDbContext<SelfManagedReferenceDbContext>(options => options.UseSqlite(connection));
        }
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthentication>("Test", _ => { });
        builder.Services.AddAuthorization(options =>
            options.AddPolicy("LabMessagingOperations", policy => policy.RequireRole("operator")));

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        LabMessaging.Map(app);
        return app;
    }

    private static async Task<HttpResponseMessage> GetAsAsync(HttpClient client, string path, string role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Test-Role", role);
        return await client.SendAsync(request);
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].ToString();
            if (role.Length == 0)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
