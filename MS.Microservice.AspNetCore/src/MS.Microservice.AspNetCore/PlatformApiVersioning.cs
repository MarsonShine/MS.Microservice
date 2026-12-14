using Asp.Versioning;
using Microsoft.Extensions.DependencyInjection;

namespace MS.Microservice.AspNetCore;

public static class PlatformApiVersioning
{
    extension(IServiceCollection services)
    {
        /// <summary>Registers URL segment versioning for MVC and Minimal APIs and groups their descriptions by version.</summary>
        public IServiceCollection AddPlatformApiVersioning(Action<MvcApiVersioningOptions>? configureMvc = null)
        {
            services.AddApiVersioning(options => options.ApiVersionReader = new UrlSegmentApiVersionReader())
                .AddMvc(options => configureMvc?.Invoke(options))
                .AddApiExplorer(options =>
                {
                    options.GroupNameFormat = "'v'VVV";
                    options.SubstituteApiVersionInUrl = true;
                });
            return services;
        }
    }
}
