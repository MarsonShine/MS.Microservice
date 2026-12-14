using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MS.Microservice.Swagger.Tests;

public sealed class VersionedSwaggerTests
{
    [Fact]
    public async Task BothAdvertisedDocumentsContainOnlyTheirVersionAndIncludeCommonPaths()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddApiVersioning(options => options.ApiVersionReader = new UrlSegmentApiVersionReader())
            .AddMvc().AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });
        builder.Services.AddPlatformSwagger(options =>
        {
            options.RoutePrefix = "docs/api";
            options.EnabledSecurity = true;
        });

        await using var app = builder.Build();
        app.UsePlatformSwagger();
        var api = app.NewVersionedApi();
        api.MapGroup("/api/v{version:apiVersion}").HasApiVersion(1, 0).MapGet("/first", () => "one");
        api.MapGroup("/api/v{version:apiVersion}").HasApiVersion(2, 0).MapGet("/second", () => "two");
        app.MapGet("/common", () => "common");
        await app.StartAsync();
        using var client = app.GetTestClient();
        var configuration = await client.GetStringAsync("/docs/api/index.js");
        foreach (var (version, path) in new[] { ("v1", "first"), ("v2", "second") })
        {
            Assert.Contains($"./{version}/swagger.json", configuration);
            using var document = JsonDocument.Parse(await client.GetStringAsync($"/docs/api/{version}/swagger.json"));
            var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).Order().ToArray();
            Assert.Equal(new[] { $"/api/{version}/{path}", "/common" }, paths);
            Assert.True(document.RootElement.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("bearer", out _));
        }
    }
}
