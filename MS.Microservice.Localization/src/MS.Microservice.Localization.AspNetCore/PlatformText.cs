using System.Globalization;
using System.Resources;
using Microsoft.Extensions.DependencyInjection;

namespace MS.Microservice.Localization.AspNetCore;

/// <summary>按当前请求语言读取指定类型的资源，关闭时使用原始文案或中性资源。</summary>
public static class PlatformText<T>
{
    private static readonly ResourceManager Resources = new(typeof(T));

    public static string Get(IServiceProvider? services, string key, string? fallback = null, params object[] arguments)
    {
        var enabled = services?.GetService<PlatformLocalizationOptions>() is not null;
        if (!enabled && fallback is not null)
        {
            return fallback;
        }

        var culture = enabled ? CultureInfo.CurrentUICulture : CultureInfo.InvariantCulture;
        var template = Resources.GetString(key, culture);
        if (template is null)
        {
            return fallback ?? throw new MissingManifestResourceException(key);
        }

        return arguments.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, arguments);
    }
}
