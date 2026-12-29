using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Xunit;

namespace MS.Microservice.Localization.Tests;

public sealed class PlatformResourcesTests
{
    [Theory]
    [InlineData("zh-CN", "服务器处理请求时发生意外错误。")]
    [InlineData("en-US", "An unexpected error occurred.")]
    [InlineData("fr-FR", "An unexpected error occurred.")]
    public void ResolvesSharedResourcesWithoutWebHost(string language, string expected)
    {
        using var provider = new ServiceCollection().AddPlatformResources().BuildServiceProvider();
        var localizer = provider.GetRequiredService<IStringLocalizer<SharedResource>>();
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(expected, localizer[SharedResource.UnexpectedError].Value);
            Assert.True(localizer["Missing"].ResourceNotFound);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Theory]
    [InlineData("zh-CN", "en-US")]
    [InlineData("", "")]
    [InlineData("invalid!", "invalid!")]
    public void RejectsInvalidOrUnsupportedDefaults(string fallback, string supported)
    {
        using var provider = new ServiceCollection().AddPlatformResources(options =>
        {
            options.DefaultCulture = fallback;
            options.SupportedCultures = [supported];
        }).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<PlatformLocalizationOptions>>().Value);
    }
}
