using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Core.FeatureManager.Internals;

namespace MS.Microservice.Core.FeatureManager
{
    public static partial class ServiceCollectionExtensions
    {
        extension(IServiceCollection services)
        {
            /// <summary>
            /// 注册功能开关相关的服务。
            /// </summary>
            /// <param name="configuration">应用程序的配置。</param>
            /// <returns>服务集合。</returns>
            public IServiceCollection AddFeatureToggle(IConfiguration configuration)
            {
                ArgumentNullException.ThrowIfNull(services);
                ArgumentNullException.ThrowIfNull(configuration);
                services.AddSingleton<IFeatureToggleProvider>(new ConfigurationFeatureToggleProvider(configuration));
                services.AddSingleton<FeatureToggleManager>();

                return services;
            }
        }
    }
}
