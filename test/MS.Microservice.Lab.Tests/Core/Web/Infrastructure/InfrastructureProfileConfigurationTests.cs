using Autofac.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.AutofacModules.Extensions;
using MS.Microservice.Persistence.EFCore.Repository;
using MS.Microservice.Persistence.SqlSugar.DbContext;
using MS.Microservice.Lab.Application.Orders;
using MS.Microservice.Lab.Infrastructure.Extensions;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public class InfrastructureProfileConfigurationTests
{
    [Fact]
    public void LabCompositionRegistersLessonsWithoutLegacyReliableWorkers()
    {
        var services = new ServiceCollection();
        services.AddApplicationInfrastructure(CreateConfiguration("Sample"));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IOrderWorkflowAppService));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IOrderQueryAppService));
        Assert.DoesNotContain(services, descriptor =>
            descriptor.ImplementationType?.Name is "OutboxPublisherBackgroundService" or "InboxConsumptionMiddleware");
    }

    [Fact]
    public void LabContainerResolvesPermissionsWithTheLocalShardEnabled()
    {
        var configuration = CreateConfiguration("Sample");
        configuration["LabTokenIssuer:SigningKey"] = "lab-local-container-configuration-test";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplicationInfrastructure(configuration);
        services.AddCustomAuthentication(configuration);

        var factory = new AutofacServiceProviderFactory();
        var builder = factory.CreateBuilder(services);
        builder.RegisterPlatformAutofacModule(configuration);
        using var provider = new AutofacServiceProvider(builder.Build());
        using var scope = provider.CreateScope();
        var repository = Assert.Single(scope.ServiceProvider.GetServices<IUserRepository>());
        Assert.Same(repository, scope.ServiceProvider.GetRequiredService<IUserRepository>());
        Assert.Null(scope.ServiceProvider.GetService<IUserAccountIdLookup>());
        Assert.Null(scope.ServiceProvider.GetService<SignInManager>());
        Assert.IsType<UserPermissionReader>(scope.ServiceProvider.GetRequiredService<IUserPermissionReader>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredKeyedService<UserSharingDemoDbContext>("UserRecord0"));
    }

    private static IConfiguration CreateConfiguration(string profile)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Infrastructure:Profile"] = profile,
                ["ConnectionStrings:ActivationConnection"] = "Host=localhost;Database=activation_test;Username=test;Password=test",
                ["ConnectionStrings:ActivationReaderConnection"] = "Host=localhost;Database=activation_test;Username=test;Password=test",
                ["ConnectionStrings:EventStoreConnection"] = "Host=localhost;Database=event_store_test;Username=test;Password=test",
                ["ConnectionStrings:Default"] = "Host=localhost;Database=sqlsugar_test;Username=test;Password=test",
                ["FzPlatformDbContextSettings:AutoTimeTracker"] = "Disabled",
                ["FzPlatformDbContextSettings:EnabledSoftDeleted"] = "true",
                ["SqlSugarOptions:IsAutoCloseConnection"] = "true",
                ["SqlSugarOptions:PrintLog"] = "false",
                ["ShardingOptions:ConnectionStrings:0"] = "Host=localhost;Database=sqlsugar_shard_test;Username=test;Password=test",
                ["ShardingOptions:DbType"] = "PostgreSQL",
                ["ShardingOptions:IsAutoCloseConnection"] = "true",
                ["ShardingOptions:PrintLog"] = "false"
            })
            .Build();
}
