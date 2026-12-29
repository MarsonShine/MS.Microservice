using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MS.Microservice.Domain;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Events;
using MS.Microservice.Domain.Identity.Token;
using MS.Microservice.Domain.Services;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Identity.Token;
using MS.Microservice.Lab.Application.Queries.Constract;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using MS.Microservice.Lab.Infrastructure.Extensions;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Persistence.EFCore.Repository;
using NSubstitute;
using Wolverine;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public sealed class LabAuthorizationTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly WebApplication _app;
    private HttpClient _client = null!;
    private const string Create = "/api/v1/user/create";
    private const string Roles = "/api/v1/user/role/list";

    public LabAuthorizationTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration["LabTokenIssuer:SigningKey"] = "local-authorization-tests-only-signing-key";
        var services = builder.Services;
        services.AddControllers().AddApplicationPart(typeof(UserController).Assembly);
        services.AddHttpContextAccessor();
        services.AddCustomConfiguration(builder.Configuration);
        services.AddCustomAuthentication(builder.Configuration);
        services.AddDbContext<ActivationDbContext>(options => options.UseSqlite(_connection));
        services.AddScoped<IDomainEventDispatcher, NoOpDomainEventDispatcher>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserDomainService, UserDomainService>();
        services.AddScoped<ITokenGenerator, BearerTokenGenerator>();
        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<IUserPasswordService, UserPasswordService>();
        services.AddScoped<SignInManager>();
        services.AddScoped<IUserCreateAppService, UserCreateAppService>();
        services.AddScoped<IUserModifyAppService, UserModifyAppService>();
        services.AddScoped(provider => new CurrentUserResolver(provider.GetRequiredService<IHttpContextAccessor>(),
            provider.GetRequiredService<IAuthorizationService>()));
        services.AddSingleton(Substitute.For<IMessageBus>());
        services.AddSingleton(Substitute.For<IUserQuery>());
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
    }

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ActivationDbContext>().Database.EnsureCreatedAsync();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<User> SignInAsync(params string[] permissions)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var user = new User("editor", "unused", "v2", false, "", 0, 0, "editor@example.org", "Editor", "other", "");
        var role = new Role("editor", "Editor");
        foreach (var permission in permissions)
        {
            role.AddAction("permission", permission);
        }
        user.AddRole(role);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var token = await scope.ServiceProvider.GetRequiredService<ITokenGenerator>().Generate(user);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return user;
    }

    private static object NewUser(params int[] roles) => new
    {
        account = "new-user",
        userName = "New User",
        passowrd = Convert.ToBase64String("Password123"u8),
        telephone = "13800138000",
        email = "new@example.org",
        roles = roles.Select(id => new { id })
    };

    [Theory]
    [InlineData("CreateUser", LabPermissions.CreateUsers)]
    [InlineData("List", LabPermissions.ReadUsers)]
    [InlineData("RoleList", LabPermissions.ReadRoles)]
    [InlineData("Modify", LabPermissions.UpdateUsers)]
    [InlineData("ModifyFunctional", LabPermissions.UpdateUsers)]
    public void ManagementEndpointsRequireExplicitPermissions(string method, string permission)
    {
        var attributes = typeof(UserController).GetMethod(method)!.GetCustomAttributes(true);
        Assert.Empty(attributes.OfType<IAllowAnonymous>());
        Assert.Equal(permission, Assert.Single(attributes.OfType<IAuthorizeData>()).Policy);
    }

    [Fact]
    public async Task AnonymousAndUnprivilegedRequestsCannotCreateUsersOrReadRoles()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync(Create, NewUser())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(Roles)).StatusCode);
        await SignInAsync(LabPermissions.ReadUsers);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync(Create, NewUser())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(Roles)).StatusCode);
        await using var scope = _app.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ActivationDbContext>().Users.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserCreationAndRoleAssignmentAreSeparatePermissions(bool canAssign)
    {
        var editor = await SignInAsync(" /User/CreateUser/ ", canAssign ? LabPermissions.AssignRoles : LabPermissions.ReadRoles);
        var roleId = editor.Roles.Single().Id;
        var response = await _client.PostAsJsonAsync(Create, NewUser(roleId));
        Assert.Equal(canAssign ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
        if (!canAssign)
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync(Create, NewUser())).StatusCode);
        }
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var saved = await db.Users.Include(u => u.Roles).SingleAsync(u => u.Account == "new-user");
        Assert.Equal(editor.Id, saved.CreatorId);
        Assert.Equal(canAssign ? [roleId] : Array.Empty<int>(), saved.Roles.Select(role => role.Id));
    }
}
