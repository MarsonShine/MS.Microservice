using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using MS.Microservice.AspNetCore;
using MS.Microservice.Core.Functional;
using MS.Microservice.Localization.AspNetCore;
using Xunit;

namespace MS.Microservice.Localization.Tests;

public sealed class LocalizedErrorResultsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Missing")]
    public async Task UnmappedOrMissingResourcesKeepPublicError(string? key)
    {
        await using var app = CreateApp();
        app.MapGet("/", (HttpContext http) =>
            LocalizedErrorResults.ToProblem<SharedResource>(http, Error.Conflict("public", ["first"]), key));
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN");
        using var response = await client.GetAsync("/");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("conflict", json.RootElement.GetProperty("code").GetString());
        Assert.Equal("public", json.RootElement.GetProperty("title").GetString());
        Assert.Equal("first", json.RootElement.GetProperty("details")[0].GetString());
    }

    [Theory]
    [InlineData("/unknown", "zh-CN", "服务器处理请求时发生意外错误。")]
    [InlineData("/exception", "zh-CN", "服务器处理请求时发生意外错误。")]
    [InlineData("/unknown", "en-US", "An unexpected error occurred.")]
    [InlineData("/exception", "en-US", "An unexpected error occurred.")]
    public async Task ServerErrorsKeepTraceAndHideInternalData(string path, string language, string expected)
    {
        await using var app = CreateApp();
        app.MapGet("/unknown", () => ApplicationErrorResults.ToProblem("unknown", "private message", ["private detail"]));
        app.MapGet("/exception", (Func<IResult>)(() => throw new InvalidOperationException("private exception")));
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(expected, json.RootElement.GetProperty("title").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
        Assert.DoesNotContain("private", body);
        Assert.False(json.RootElement.TryGetProperty("details", out _));
        if (path == "/unknown")
        {
            Assert.Equal("unexpected", json.RootElement.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task MissingManifestKeepsAlreadyFormattedPublicMessage()
    {
        await using var app = CreateApp();
        Assert.Equal("Invalid {value}", PlatformText<LocalizedErrorResultsTests>.Get(
            app.Services, "Missing", "Invalid {value}", 42));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task HostDefinedErrorsKeepPublicContent(int status)
    {
        await using var app = CreateApp();
        app.MapGet("/", () => Results.Problem(statusCode: status, title: "Host title", detail: "Retry later",
            extensions: new Dictionary<string, object?> { ["details"] = "public" }));
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN");
        using var response = await client.GetAsync("/");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("Host title", body.RootElement.GetProperty("title").GetString());
        Assert.Equal("Retry later", body.RootElement.GetProperty("detail").GetString());
        Assert.Equal("public", body.RootElement.GetProperty("details").GetString());
    }

    private static WebApplication CreateApp()
    {
        var builder = ServiceHost.CreateBuilder([]);
        builder.WebHost.UseTestServer();
        builder.Services.AddPlatformLocalization();
        builder.Services.AddPlatformHttp(builder.Configuration);
        var app = builder.Build();
        app.UsePlatformLocalization();
        app.UsePlatformHttp();
        return app;
    }
}
