using Autofac;
using MS.Microservice.Domain.Services;
using MS.Microservice.Domain.Services.Interfaces;

namespace MS.Microservice.Lab.AutofacModules;

public class DomainServiceModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<UserDomainService>()
            .As<IUserDomainService>()
            .InstancePerDependency();
    }
}
