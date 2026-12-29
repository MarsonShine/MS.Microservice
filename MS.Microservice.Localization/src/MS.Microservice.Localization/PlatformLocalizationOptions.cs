using System.Globalization;
using Microsoft.Extensions.DependencyInjection;

namespace MS.Microservice.Localization;

/// <summary>指定可用的界面语言以及请求未匹配时使用的语言。</summary>
public sealed class PlatformLocalizationOptions
{
    /// <summary>控制平台本地化。关闭时跳过服务注册和语言协商。</summary>
    public bool Enabled { get; set; } = true;
    public string DefaultCulture { get; set; } = "en-US";
    public string[] SupportedCultures { get; set; } = ["en-US", "zh-CN"];

    internal bool IsValid()
    {
        if (SupportedCultures is not { Length: > 0 }
            || !SupportedCultures.Contains(DefaultCulture, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            foreach (var name in SupportedCultures)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    return false;
                }

                CultureInfo.GetCultureInfo(name, predefinedOnly: true);
            }

            return true;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }
}

public static class LocalizationServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>注册 RESX 资源查找服务，并检查语言列表是否有效且包含默认语言。</summary>
        public IServiceCollection AddPlatformResources(PlatformLocalizationOptions? settings = null)
        {
            settings ??= new PlatformLocalizationOptions();
            if (!settings.Enabled)
            {
                return services;
            }

            if (!settings.IsValid())
            {
                throw new ArgumentException("SupportedCultures must contain valid cultures including DefaultCulture.", nameof(settings));
            }

            services.AddLogging();
            return services.AddLocalization();
        }
    }
}
