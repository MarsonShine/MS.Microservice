using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Lab.Infrastructure.Authorizations.Handlers;
using MS.Microservice.Lab.Infrastructure.Extensions;
using NSubstitute;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public class RbacAuthorizationHandlerLifetimeTests
{
    [Fact]
    public void AddCustomAuthentication_RegistersRbacHandlerAsScoped()
    {
        var services = CreateServices();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var descriptor = Assert.Single(services, entry => entry.ServiceType == typeof(IAuthorizationHandler)
            && entry.ImplementationFactory?.Invoke(scope.ServiceProvider) is RbacAuthorizationHandler);

        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void RbacAuthorizationHandler_IsReusedWithinScopeAndIsolatedBetweenScopes()
    {
        var services = CreateServices();
        using var serviceProvider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });

        using var firstScope = serviceProvider.CreateScope();
        var firstHandler = GetRbacHandler(firstScope.ServiceProvider);
        var sameScopeHandler = GetRbacHandler(firstScope.ServiceProvider);

        using var secondScope = serviceProvider.CreateScope();
        var secondHandler = GetRbacHandler(secondScope.ServiceProvider);

        Assert.Same(firstHandler, sameScopeHandler);
        Assert.NotSame(firstHandler, secondHandler);
    }

    private static ServiceCollection CreateServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LabTokenIssuer:Issuer"] = "http://lab.test",
                ["LabTokenIssuer:Audience"] = "ms-lab",
                ["LabTokenIssuer:SigningKey"] = "external-jwt-security-key-32-characters-long",
                ["IdentityOptions:JwtBearerOption:Audiences:0"] = "test-audience",
                ["IdentityOptions:JwtBearerOption:Issuers:0"] = "test-issuer",
                ["IdentityOptions:JwtBearerOption:SecurityKeys:0"] = "external-jwt-security-key-32-characters-long",
                ["IdentityOptions:JwtBearerOption:Expires"] = "3600"
            })
            .Build();

        services.AddCustomConfiguration(configuration);
        services.AddCustomAuthentication(configuration);
        services.AddScoped(_ => Substitute.For<IUserPermissionReader>());
        return services;
    }

    private static RbacAuthorizationHandler GetRbacHandler(IServiceProvider serviceProvider)
        => serviceProvider
            .GetServices<IAuthorizationHandler>()
            .OfType<RbacAuthorizationHandler>()
            .Single();
}
