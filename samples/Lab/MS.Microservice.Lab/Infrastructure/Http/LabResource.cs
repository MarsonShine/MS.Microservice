using MS.Microservice.Localization.AspNetCore;

namespace MS.Microservice.Lab.Infrastructure.Http;

internal sealed class LabResource
{
    internal static string Text(HttpContext? context, string key)
        => PlatformText<LabResource>.Get(context?.RequestServices, key);
}
