using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using MS.Microservice.AspNetCore;
using MS.Microservice.Localization.AspNetCore;
using Xunit;

namespace MS.Microservice.Localization.Tests;

public sealed class RequestLocalizationTests
{
    [Theory]
    [InlineData(null, "en-US")]
    [InlineData("fr-FR", "en-US")]
    [InlineData("en-US;q=0.2,zh-CN;q=0.9", "zh-CN")]
    [InlineData("zh-CN", "zh-CN")]
    public async Task OnlyAcceptLanguageSelectsUiCulture(string? header, string expected)
    {
        await using var app = CreateApp();
        var format = CultureInfo.CurrentCulture.Name;
        app.MapGet("/", () => $"{CultureInfo.CurrentUICulture.Name}/{CultureInfo.CurrentCulture.Name}");
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("Cookie", ".AspNetCore.Culture=c=zh-CN|uic=zh-CN");
        if (header is not null)
        {
            client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(header);
        }

        Assert.Equal($"{expected}/{format}", await client.GetStringAsync("/?culture=zh-CN"));
    }

    [Fact]
    public async Task OverlappingRequestsUseTheirOwnResources()
    {
        await using var app = CreateApp();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        app.MapGet("/", async (IStringLocalizer<SharedResource> resources) =>
        {
            if (Interlocked.Increment(ref count) == 2)
            {
                entered.SetResult();
            }

            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return resources[SharedResource.UnexpectedError].Value;
        });
        await app.StartAsync();
        using var english = app.GetTestClient();
        using var chinese = app.GetTestClient();
        english.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US");
        chinese.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN");

        var titles = await Task.WhenAll(english.GetStringAsync("/"), chinese.GetStringAsync("/"));

        Assert.Equal("An unexpected error occurred.", titles[0]);
        Assert.Equal("服务器处理请求时发生意外错误。", titles[1]);
    }

    [Theory]
    [InlineData(true, "zh-CN")]
    [InlineData(false, "off")]
    public async Task ConfigurationControlsNegotiationAndServerErrors(bool enabled, string expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var section = builder.Configuration.GetSection("Localization");
        section["Enabled"] = enabled.ToString();
        section["DefaultCulture"] = enabled ? "zh-CN" : "invalid!";
        section["SupportedCultures:0"] = "zh-CN";
        builder.Services.AddPlatformLocalization(section);
        await using var app = builder.Build();
        app.UsePlatformLocalization();
        app.MapGet("/", (HttpContext http) =>
            http.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name ?? "off");
        app.MapGet("/error", () => ApplicationErrorResults.ToProblem("unknown", "private"));
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US");
        Assert.Equal(expected, await client.GetStringAsync("/"));
        using var response = await client.GetAsync("/error");
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(enabled ? "服务器处理请求时发生意外错误。" : "An unexpected error occurred.", json.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public void DisabledRegistrationLeavesHostServicesUntouched()
    {
        var services = new ServiceCollection();
        services.AddPlatformLocalization(options => options.Enabled = false);
        Assert.Empty(services);
    }

    [Fact]
    public void StandaloneResourcesDoNotEnableDisabledHttpLocalization()
    {
        var services = new ServiceCollection().AddPlatformResources();
        services.AddPlatformLocalization(options => options.Enabled = false);
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<IProblemDetailsService>());
        Assert.Equal("Original", PlatformText<SharedResource>.Get(provider, SharedResource.UnexpectedError, "Original"));
    }

    private static WebApplication CreateApp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddPlatformLocalization();
        var app = builder.Build();
        app.UsePlatformLocalization();
        return app;
    }
}
