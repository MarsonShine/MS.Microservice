using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Lab.Infrastructure.Labs;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.MultiTenancy.AspNetCore;
using Xunit;

namespace MS.Microservice.Lab.Tests.Tools;

public sealed class TenantNotesTests
{
    [Fact]
    public async Task ExplicitMigrationRerunsPreserveTenantOwnershipAndParallelKeys()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tenant-notes-{Guid.NewGuid():N}.db");
        try
        {
            var builder = WebApplication.CreateBuilder();
            Assert.False(TenantNotesLab.Add(builder, true));
            Assert.DoesNotContain(builder.Services, service => service.ServiceType == typeof(TenantNotes));
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MultiTenancy:Enabled"] = "true",
                ["MultiTenancy:Database"] = path,
                ["MultiTenancy:Members:a:0"] = "operator",
                ["MultiTenancy:Members:b:0"] = "operator"
            });
            Assert.False(TenantNotesLab.Add(builder, false));
            Assert.True(TenantNotesLab.Add(builder, true));
            await using var app = builder.Build();
            var jobs = app.Services.GetRequiredService<TenantJobRunner>();
            Assert.False(File.Exists(path));
            await TenantNotes.MigrateAsync(path);
            foreach (var tenant in new[] { "a", "b" })
            {
                await jobs.RunAsync(tenant, async (services, token) =>
                {
                    await services.GetRequiredService<TenantNotes>().WriteAsync("shared", new(tenant, null), token);
                    return true;
                });
            }
            await TenantNotes.MigrateAsync(path);
            foreach (var tenant in new[] { "a", "b" })
            {
                var content = await jobs.RunAsync(tenant, async (services, token) =>
                {
                    var notes = services.GetRequiredService<TenantNotes>();
                    var revision = await notes.RevisionAsync("shared", token);
                    Assert.NotNull(revision);
                    return await notes.ReadAsync("shared", revision.Value, token);
                });
                Assert.Equal(tenant, content!.Text);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpAccessUsesCurrentRevisionAndKeepsBothOwnersIsolated(bool versioningEnabled)
    {
        var path = Path.Combine(Path.GetTempPath(), $"http-tenant-notes-{Guid.NewGuid():N}.db");
        try
        {
            await TenantNotes.MigrateAsync(path);
            using var host = new ToolDemoTestHost(new Dictionary<string, string?>
            {
                ["Http:ApiVersioning:Enabled"] = versioningEnabled.ToString(),
                ["MultiTenancy:Enabled"] = "true",
                ["MultiTenancy:Database"] = path,
                ["MultiTenancy:SubjectIssuer"] = ClaimsIdentity.DefaultIssuer,
                ["MultiTenancy:Members:north:0"] = "alice",
                ["MultiTenancy:Members:south:0"] = "alice"
            });
            const string north = "/lab/tenant-notes/one?tenant=north";
            const string south = "/lab/tenant-notes/one?tenant=south";
            Assert.Equal(HttpStatusCode.NoContent, (await host.Client.PutAsJsonAsync(north, new NoteContent("first", null))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(south)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await host.Client.PutAsJsonAsync(south, new NoteContent("second", null))).StatusCode);
            Assert.Equal("first", (await host.Client.GetFromJsonAsync<NoteContent>(north))!.Text);
            Assert.Equal("second", (await host.Client.GetFromJsonAsync<NoteContent>(south))!.Text);
            Assert.Equal(HttpStatusCode.NoContent, (await host.Client.PutAsJsonAsync(north, new NoteContent("updated", null))).StatusCode);
            Assert.Equal("updated", (await host.Client.GetFromJsonAsync<NoteContent>(north))!.Text);
            Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync(north)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(north)).StatusCode);
            Assert.Equal("second", (await host.Client.GetFromJsonAsync<NoteContent>(south))!.Text);
            Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync("/lab/tenant-notes/one?tenant=missing")).StatusCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MigrationDeclinesExistingDataWhoseOwnershipIsUnknown()
    {
        var path = Path.Combine(Path.GetTempPath(), $"non-tenant-{Guid.NewGuid():N}.db");
        try
        {
            await LabCsvDatabase.InitializeAsync(path);
            await Assert.ThrowsAsync<InvalidOperationException>(() => TenantNotes.MigrateAsync(path));
            Assert.True(await LabCsvDatabase.IsInitializedAsync(path, default));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
