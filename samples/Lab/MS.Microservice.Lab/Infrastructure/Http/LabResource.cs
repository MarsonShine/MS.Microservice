using System.Globalization;
using System.Resources;
using Microsoft.AspNetCore.Localization;

namespace MS.Microservice.Lab.Infrastructure.Http;

internal static class LabResource
{
    private static readonly ResourceManager Resources = new(typeof(LabResource));

    internal static string Text(HttpContext? context, string key)
    {
        // 关闭请求语言协商时沿用 Lab 原有的中英文文案，避免跟随服务器的区域设置。
        var culture = context?.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture
            ?? CultureInfo.InvariantCulture;
        return Resources.GetString(key, culture) ?? throw new MissingManifestResourceException(key);
    }
}
