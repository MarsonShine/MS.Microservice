using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.Core.Identity;
using NSubstitute;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Domain;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Domain.Aggregates.LogAggregate.Repository;
using MS.Microservice.Domain.SqlSugar.Repository;
using MS.Microservice.Infrastructure.Messaging;
using MS.Microservice.Infrastructure.EventSourcing;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Persistence.SqlSugar.Advance.Sharding;
using MS.Microservice.Persistence.SqlSugar.DbContext;
using Xunit;

namespace MS.Microservice.Infrastructure.Tests.DependencyInjection;

public sealed class PersistenceRegistrationTests
{
    [Fact]
    public void AddMicroserviceEfCorePersistence_ShouldCompleteServiceRegistration()
    {
        var services = new ServiceCollection();

        services.AddMicroserviceEfCorePersistence(CreateConfiguration());

        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(ActivationDbContext));
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IUserRepository));
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(ILogRepository));
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IDomainEventDispatcher));
    }

    [Fact]
    public void AddMicroserviceSqlSugarPersistence_ShouldCompleteServiceRegistration()
    {
        var services = new ServiceCollection();

        services.AddMicroserviceSqlSugarPersistence(CreateConfiguration());

        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(UserDemoDbContext));
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IUserDemoRepository));
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IUserHashSplitSqlSugarClientFactory));
        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IUserSpecificSqlSugarClientProvider));
    }

    [Fact]
    public void UserShardTracksAuthenticatedIdentityAndLogsOnlyParameterCount()
    {
        var configuration = CreateConfiguration();
        configuration["ShardingOptions:ConnectionStrings:1"] = "Host=localhost;Database=second";
        configuration["ShardingOptions:PrintLog"] = "true";
        var logger = Substitute.For<ILogger<UserSharingDemoDbContext>>();
        var context = new DefaultHttpContext();
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(context);
        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddSingleton(logger);
        services.AddMicroserviceSqlSugarPersistence(configuration);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var clients = scope.ServiceProvider.GetRequiredService<IUserSpecificSqlSugarClientProvider>();

        Assert.Throws<UnauthorizedAccessException>(() => clients.Client);
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtClaimTypes.Id, "3")]));
        Assert.Throws<UnauthorizedAccessException>(() => clients.Client);
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtClaimTypes.Id, "3")], "test"));
        var odd = clients.Client;
        Assert.Same(scope.ServiceProvider.GetRequiredKeyedService<UserSharingDemoDbContext>("UserRecord1"), odd);
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtClaimTypes.Id, "4")], "test"));
        Assert.Same(scope.ServiceProvider.GetRequiredKeyedService<UserSharingDemoDbContext>("UserRecord0"), clients.Client);

        odd.CurrentConnectionConfig.AopEvents.OnLogExecuting("private SQL", [new SqlSugar.SugarParameter("name", "private value")]);
        var entry = Assert.Single(logger.ReceivedCalls(), call => call.GetMethodInfo().Name == nameof(ILogger.Log));
        Assert.DoesNotContain("private", entry.GetArguments()[2]!.ToString());
    }

    [Fact]
    public void NoShardsReportsConfigurationFailureForAuthenticatedUser()
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtClaimTypes.Id, "42")], "test"))
        });
        using var services = new ServiceCollection().BuildServiceProvider();
        var factory = new UserHashSplitSqlSugarClientFactory(services, Options.Create(new ShardingOptions()));
        var clients = new UserSpecificSqlSugarClientProvider(accessor, factory);
        Assert.Throws<InvalidOperationException>(() => clients.Client);
        Assert.Throws<ArgumentOutOfRangeException>("userId", () => factory.GetSqlSugarClient(-1));
    }

    private static IConfiguration CreateConfiguration()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:ActivationConnection"] = "Host=localhost;Database=activation_test;Username=test;Password=test",
                ["ConnectionStrings:EventStoreConnection"] = "Host=localhost;Database=event_store_test;Username=test;Password=test",
                ["ConnectionStrings:Default"] = "Host=localhost;Database=sqlsugar_test;Username=test;Password=test",
                ["FzPlatformDbContextSettings:AutoTimeTracker"] = "Disabled",
                ["FzPlatformDbContextSettings:EnabledSoftDeleted"] = "true",
                ["SqlSugarOptions:IsAutoCloseConnection"] = "true",
                ["SqlSugarOptions:PrintLog"] = "false",
                ["ShardingOptions:ConnectionStrings:0"] = "Host=localhost;Database=sqlsugar_shard_test;Username=test;Password=test",
                ["ShardingOptions:DbType"] = "PostgreSQL",
                ["ShardingOptions:IsAutoCloseConnection"] = "true",
                ["ShardingOptions:PrintLog"] = "false",
            })
            .Build();
    }
}
