using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MS.Microservice.Localization.AspNetCore;

public static class PlatformLocalizationExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>从指定配置节读取开关、默认语言和支持列表，重启宿主后生效。</summary>
        public IServiceCollection AddPlatformLocalization(IConfigurationSection section)
        {
            ArgumentNullException.ThrowIfNull(section);
            return services.AddPlatformLocalization(options =>
            {
                options.Enabled = section.GetValue(nameof(options.Enabled), options.Enabled);
                options.DefaultCulture = section[nameof(options.DefaultCulture)] ?? options.DefaultCulture;
                options.SupportedCultures = section.GetSection(nameof(options.SupportedCultures)).Get<string[]>()
                    ?? options.SupportedCultures;
            });
        }

        /// <summary>注册界面语言和 RESX 资源，并为 5xx ProblemDetails 设置安全的通用标题。</summary>
        public IServiceCollection AddPlatformLocalization(Action<PlatformLocalizationOptions>? configure = null)
        {
            services.AddPlatformResources(configure);
            services.AddProblemDetails();
            // 在宿主完成配置后追加处理，保留原有的 traceId 等响应约定。
            services.AddOptions<ProblemDetailsOptions>().PostConfigure<IOptions<PlatformLocalizationOptions>>((options, settings) =>
            {
                if (settings.Value.Enabled)
                {
                    options.CustomizeProblemDetails += LocalizedErrorResults.LocalizeServerError;
                }
            });
            return services;
        }
    }

    extension(IApplicationBuilder app)
    {
        /// <summary>按 Accept-Language 选择界面语言，保留宿主的日期和数字格式。请在异常处理前调用。</summary>
        public IApplicationBuilder UsePlatformLocalization()
        {
            var settings = app.ApplicationServices.GetRequiredService<IOptions<PlatformLocalizationOptions>>().Value;
            if (!settings.Enabled)
            {
                return app;
            }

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
