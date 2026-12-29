using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MS.Microservice.Localization.AspNetCore;

public static class PlatformLocalizationExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>注册界面语言和 RESX 资源，默认支持英语和简体中文。</summary>
        public IServiceCollection AddPlatformLocalization(Action<PlatformLocalizationOptions>? configure = null)
            => services.AddPlatformResources(configure);
    }

    extension(IApplicationBuilder app)
    {
        /// <summary>按 Accept-Language 选择界面语言，保留宿主的日期和数字格式。请在异常处理前调用。</summary>
        public IApplicationBuilder UsePlatformLocalization()
        {
            var settings = app.ApplicationServices.GetRequiredService<IOptions<PlatformLocalizationOptions>>().Value;
            return app.UseRequestLocalization(new RequestLocalizationOptions
            {
                DefaultRequestCulture = new RequestCulture(CultureInfo.CurrentCulture, CultureInfo.GetCultureInfo(settings.DefaultCulture)),
                SupportedCultures = null,
                SupportedUICultures = settings.SupportedCultures.Select(CultureInfo.GetCultureInfo).ToArray(),
                RequestCultureProviders = [new AcceptLanguageHeaderRequestCultureProvider()]
            });
        }
    }
}
