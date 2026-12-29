using Autofac;

namespace MS.Microservice.Lab.AutofacModules.Extensions
{
    public static partial class AutofacModuleExtensions
    {
        extension(ContainerBuilder builder)
        {
            public void RegisterPlatformAutofacModule(IConfiguration configuration)
            {
                builder
                    .RegisterModule<IdentityApplicationModule>()
                    .RegisterModule<DomainServiceModule>()
                    .RegisterModule(new AppServiceModule(configuration.GetConnectionString("ActivationReaderConnection")!));
            }
        }
    }
}
