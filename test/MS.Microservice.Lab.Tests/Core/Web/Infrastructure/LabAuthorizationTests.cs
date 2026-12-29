using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using System.Text.Json;
using MS.Microservice.Lab.Infrastructure.HealthChecks;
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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MS.Microservice.Domain.Aggregates.OrderAggregate;
using MS.Microservice.Domain.EventSourcing;
using MS.Microservice.Infrastructure.EventSourcing;
using MS.Microservice.Infrastructure.EventSourcing.Orders;
using MS.Microservice.Lab.Application.Orders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AspNetCore.Uploads;
using MS.Microservice.Caching;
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
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using MS.Microservice.Lab.Infrastructure.Extensions;
using MS.Microservice.MultiTenancy.AspNetCore;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Persistence.EFCore.Repository;
using NSubstitute;
using Wolverine;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public sealed class LabAuthorizationTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly SqliteConnection _events = new("Data Source=:memory:");
    private readonly WebApplication _app;
    private HttpClient _client = null!;
    private const string PreviousKey = "previous-lab-key-only-for-local-tests";
    private const string UntrustedKey = "different-external-signing-key-for-tests";
    private const string Create = "/api/v1/user/create";
    private const string Roles = "/api/v1/user/role/list";

    public LabAuthorizationTests()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration["LabTokenIssuer:SigningKey"] = "local-authorization-tests-only-signing-key";
        builder.Configuration["LabTokenIssuer:PreviousSigningKeys:0"] = PreviousKey;
        builder.Configuration["IdentityOptions:JwtBearerOption:SecurityKeys:0"] = UntrustedKey;
        builder.Configuration["IdentityOptions:JwtBearerOption:Issuers:0"] = "https://other.test";
        builder.Configuration["IdentityOptions:JwtBearerOption:Audiences:0"] = "other";
        var services = builder.Services;
        services.AddControllers().AddApplicationPart(typeof(UserController).Assembly);
        services.AddHttpContextAccessor();
        services.AddHealthChecks();
        services.AddScoped<FileUploadValidator>();
        services.AddToolDemoApi();
        services.AddGovernedCaching();
        services.AddSingleton<CacheDemo>();
        services.AddTenantResolution(directory => directory.SubjectIssuer = "http://localhost:5210");
        services.AddCustomConfiguration(builder.Configuration);
        services.AddCustomAuthentication(builder.Configuration);
        services.AddDbContext<ActivationDbContext>(options => options.UseSqlite(_connection));
        services.AddPostgresEventSourcing("Host=localhost;Database=unused");
        services.RemoveAll<IDbContextOptionsConfiguration<EventStoreDbContext>>();
        services.ConfigureDbContext<EventStoreDbContext>(options => options.UseSqlite(_events));
        services.AddScoped(provider => new OrderCommandService(provider.GetRequiredService<IEventStore>(),
            provider.GetRequiredService<ISnapshotStore>(), snapshotFrequency: 1));
        services.AddScoped<IOrderWorkflowAppService, OrderWorkflowAppService>();
        services.AddScoped<IOrderQueryAppService, OrderQueryAppService>();
        services.AddScoped<IDomainEventDispatcher, NoOpDomainEventDispatcher>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserDomainService, UserDomainService>();
        services.AddScoped<ITokenGenerator, BearerTokenGenerator>();
        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<IUserPasswordService, UserPasswordService>();
        services.AddScoped<IUserCreateAppService, UserCreateAppService>();
        services.AddScoped<IUserModifyAppService, UserModifyAppService>();
        services.AddScoped(provider => new CurrentUserResolver(provider.GetRequiredService<IHttpContextAccessor>(),
            provider.GetRequiredService<IAuthorizationService>()));
        services.AddSingleton(Substitute.For<IMessageBus>());
        services.AddSingleton(Substitute.For<IUserQuery>());
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseTenantResolution();
        _app.UseAuthorization();
        _app.MapControllers();
        _app.MapPlatformHealthChecks();
        _app.MapGet("/unmarked", () => "protected");
        _app.MapGet("/tenant-owner", (ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier))
            .WithMetadata(new TenantRequired()).RequireAuthorization();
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
        await _events.DisposeAsync();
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
    [InlineData("http://localhost:5210", "ms-lab", PreviousKey, HttpStatusCode.OK)]
    [InlineData("https://other.test", "ms-lab", PreviousKey, HttpStatusCode.Unauthorized)]
    [InlineData("http://localhost:5210", "other", PreviousKey, HttpStatusCode.Unauthorized)]
    [InlineData("http://localhost:5210", "ms-lab", UntrustedKey, HttpStatusCode.Unauthorized)]
    public async Task OnlyLocalIssuerAndRotationKeysAreTrusted(string issuer, string audience, string key, HttpStatusCode expected)
    {
        var user = await SignInAsync();
        var generator = new BearerTokenGenerator(Options.Create(new LabTokenIssuerOptions
        {
            Issuer = issuer,
            Audience = audience,
            SigningKey = key
        }), TimeProvider.System);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await generator.Generate(user));
        Assert.Equal(expected, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Fact]
    public async Task LocalTokensUseTheSameAccountForCacheOwnershipAndTenantMembership()
    {
        const string cache = "/api/lab/tools/cache";
        const string tenant = "/tenant-owner?tenant=alpha";
        var editor = await SignInAsync();
        var directory = _app.Services.GetRequiredService<TenantDirectory>();
        directory.Members["alpha"] = [editor.Id.ToString()];

        using var update = await _client.PutAsJsonAsync(cache, new CacheDemoWriteRequest { Value = "editor-only" });
        Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        Assert.Equal("editor-only", (await _client.GetFromJsonAsync<CacheDemoResult>(cache))!.Value);
        Assert.Equal(editor.Id.ToString(), await _client.GetStringAsync(tenant));

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var other = new User("other", "", "", false, "", 1, 1, "", "Editor", "second", "");
        db.Users.Add(other);
        await db.SaveChangesAsync();
        var token = await scope.ServiceProvider.GetRequiredService<ITokenGenerator>().Generate(other);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.NotEqual("editor-only", (await _client.GetFromJsonAsync<CacheDemoResult>(cache))!.Value);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync(tenant)).StatusCode);
    }

    [Fact]
    public async Task OrderAccessUsesTheCreatorAcrossSnapshotsAndRestrictsLegacyOrders()
    {
        var id = Guid.NewGuid();
        var path = $"/api/v1/orders/{id}";
        var request = new
        {
            customerId = "2",
            currency = "CNY",
            ownerId = 2
        };
        await using var scope = _app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await _events.OpenAsync();
        await services.GetRequiredService<EventStoreDbContext>().Database.EnsureCreatedAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync($"{path}/create", request)).StatusCode);
        var owner = await SignInAsync("orders.create");
        var ownerToken = _client.DefaultRequestHeaders.Authorization;
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync($"{path}/create", request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(path)).StatusCode);
        var store = services.GetRequiredService<IEventStore>();
        var stream = OrderAggregate.GetStreamId(id);
        var created = Assert.Single(await store.LoadStreamAsync<OrderEvent>(stream));
        Assert.Equal(owner.Id.ToString(), created.Metadata.UserId);

        var db = services.GetRequiredService<ActivationDbContext>();
        var reader = new User("reader", "", "", false, "", 0, 0, "", "Editor", "reader", "");
        var manager = new User("manager", "", "", false, "", 0, 0, "", "Manager", "manager", "");
        var role = new Role("manager", "Manager");
        role.AddAction("orders", "orders.manage");
        manager.AddRole(role);
        db.Users.AddRange(reader, manager);
        await db.SaveChangesAsync();
        var issuer = services.GetRequiredService<ITokenGenerator>();
        _client.DefaultRequestHeaders.Authorization = new("Bearer", await issuer.Generate(reader));
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync($"{path}/create", request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path)).StatusCode);
        var item = new
        {
            productId = "p",
            unitPrice = 1,
            quantity = 1
        };
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync($"{path}/items/add", item)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync($"{path}/items/remove", item)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync($"{path}/confirm", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync($"{path}/cancel", new
        {
            reason = "test"
        })).StatusCode);
        Assert.Single(await store.LoadStreamAsync<OrderEvent>(stream));

        _client.DefaultRequestHeaders.Authorization = ownerToken;
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync($"{path}/items/add", item)).StatusCode);
        Assert.Equal(2, (await store.LoadStreamAsync<OrderEvent>(stream)).Count);
        var legacy = Guid.NewGuid();
        var legacyPath = $"/api/v1/orders/{legacy}";
        await store.AppendToStreamAsync<OrderEvent>(OrderAggregate.GetStreamId(legacy), OrderAggregate.StreamType, 0,
            [new OrderCreated(legacy, owner.Id.ToString(), "CNY")], _ => new EventMetadata(UserId: owner.Id.ToString()));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(legacyPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync($"{legacyPath}/items/add", item)).StatusCode);

        _client.DefaultRequestHeaders.Authorization = new("Bearer", await issuer.Generate(manager));
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(legacyPath)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsync($"{path}/confirm", null)).StatusCode);
        var history = await store.LoadStreamAsync<OrderEvent>(stream);
        Assert.IsType<OrderConfirmed>(history[^1].Data);
        Assert.Equal(manager.Id.ToString(), history[^1].Metadata.UserId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _client.PostAsJsonAsync($"/api/v1/orders/{Guid.NewGuid()}/create", request)).StatusCode);

        manager.Roles.Clear();
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("sub")]
    [InlineData(ClaimTypes.NameIdentifier)]
    public async Task ConflictingOrAmbiguousSubjectsDoNotAuthenticate(string conflict)
    {
        var user = await SignInAsync();
        var claims = new ClaimsIdentity();
        claims.AddClaim(new Claim("id", user.Id.ToString()));
        claims.AddClaim(new Claim("token_version", user.TokenVersion.ToString()));
        if (conflict != "sub")
        {
            claims.AddClaim(new Claim("sub", user.Id.ToString()));
        }
        claims.AddClaim(new Claim(conflict, (user.Id + 1).ToString()));

        SetSignedClaims(claims);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("-1")]
    [InlineData("invalid")]
    [InlineData("0", "0")]
    public async Task SessionRequiresOneValidTokenVersion(string? version, string? duplicate = null)
    {
        var user = await SignInAsync();
        var claims = new ClaimsIdentity([new Claim("id", user.Id.ToString()), new Claim("sub", user.Id.ToString())]);
        if (version is not null)
        {
            claims.AddClaim(new Claim("token_version", version));
        }

        if (duplicate is not null)
        {
            claims.AddClaim(new Claim("token_version", duplicate));
        }

        SetSignedClaims(claims);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    private void SetSignedClaims(ClaimsIdentity claims)
    {
        var handler = new JwtSecurityTokenHandler();
        handler.OutboundClaimTypeMap.Clear();
        var token = handler.CreateEncodedJwt(new SecurityTokenDescriptor
        {
            Subject = claims,
            Issuer = "http://localhost:5210",
            Audience = "ms-lab",
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(PreviousKey)),
                SecurityAlgorithms.HmacSha256)
        });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    [Fact]
    public async Task LogoutAllInvalidatesEveryTokenForOnlyThatAccount()
    {
        var user = await SignInAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        var issuer = scope.ServiceProvider.GetRequiredService<ITokenGenerator>();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var other = new User("other", "", "", false, "", 1, 1, "", "Other", "second", "");
        db.Users.Add(other);
        await db.SaveChangesAsync();
        var unrelatedToken = await issuer.Generate(other);
        var another = await new BearerTokenGenerator(Options.Create(new LabTokenIssuerOptions
        {
            Issuer = "http://localhost:5210",
            Audience = "ms-lab",
            SigningKey = PreviousKey
        }), TimeProvider.System).Generate(user);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync("/api/v1/account/logout-all", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", another);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", unrelatedToken);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/unmarked")).StatusCode);
        var current = await db.Users.SingleAsync(u => u.Id == user.Id);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await issuer.Generate(current));
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Theory]
    [InlineData("create", null)]
    [InlineData("create", "invalid!")]
    [InlineData("modify", "invalid!")]
    [InlineData("modify-functional", "invalid!")]
    public async Task MalformedPasswordDoesNotChangeAnAccount(string route, string? password)
    {
        var actor = await SignInAsync(LabPermissions.CreateUsers, LabPermissions.UpdateUsers);
        using var response = await _client.PostAsJsonAsync($"/api/v1/user/{route}", new
        {
            account = route == "create" ? "new-user" : actor.Account,
            userName = "Changed",
            passowrd = password,
            telephone = "13800138000",
            email = "new@example.org",
            roles = actor.Roles.Select(role => new { role.Id })
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var unchanged = await db.Users.SingleAsync();
        Assert.Equal(actor.Name, unchanged.Name);
        Assert.Equal(actor.TokenVersion, unchanged.TokenVersion);
    }

    [Fact]
    public async Task ChangingOwnPasswordRevokesTheCurrentTokenWithoutRequiringPasswordResetPermission()
    {
        var actor = await SignInAsync(LabPermissions.UpdateUsers);
        using var edit = await _client.PostAsJsonAsync("/api/v1/user/modify-functional", new
        {
            account = actor.Account,
            userName = actor.Name,
            passowrd = Convert.ToBase64String("AnotherPass123"u8),
            telephone = "",
            email = actor.Email,
            roles = actor.Roles.Select(role => new { role.Id })
        });

        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Fact]
    public async Task ReenablingAnAccountDoesNotReviveItsOldToken()
    {
        await SignInAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var user = await db.Users.SingleAsync();
        db.Entry(user).Property(u => u.IsDisabled).CurrentValue = true;
        await db.SaveChangesAsync();
        db.Entry(user).Property(u => u.IsDisabled).CurrentValue = false;
        await db.SaveChangesAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Fact]
    public async Task AdminCannotDelegateProtectedRolesOrChangeOwnMembership()
    {
        var actor = await SignInAsync(LabPermissions.CreateUsers, LabPermissions.UpdateUsers, LabPermissions.AssignRoles);
        using var create = await _client.PostAsJsonAsync(Create, NewUser(actor.Roles.Single().Id));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        using var edit = await _client.PostAsJsonAsync("/api/v1/user/modify-functional", new
        {
            account = actor.Account,
            userName = "Modified",
            passowrd = "",
            telephone = "",
            email = "",
            roles = Array.Empty<int>()
        });
        Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var saved = await db.Users.Include(u => u.Roles).SingleAsync();
        Assert.Single(saved.Roles);
        Assert.Equal(actor.Name, saved.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdminCanResetOnlyOrdinaryUsersAndTheirTokensExpire(bool privileged)
    {
        await SignInAsync(LabPermissions.UpdateUsers, LabPermissions.ResetPassword);
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var target = new User("target", "unused", "v2", false, "", 31, 32, "", "Original", "target", "");
        if (privileged)
        {
            target.AddRole(await db.Roles.SingleAsync());
        }
        db.Users.Add(target);
        await db.SaveChangesAsync();
        var token = await scope.ServiceProvider.GetRequiredService<ITokenGenerator>().Generate(target);
        using var response = await _client.PostAsJsonAsync("/api/v1/user/modify-functional", new
        {
            account = target.Account,
            userName = "Updated",
            passowrd = Convert.ToBase64String("AnotherPass123"u8),
            telephone = "",
            email = "",
            roles = target.Roles.Select(role => new { role.Id })
        });
        Assert.Equal(privileged ? HttpStatusCode.Forbidden : HttpStatusCode.OK, response.StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(privileged ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Fact]
    public async Task FallbackProtectsUnmarkedRoutesAndLeavesLoginAndHealthAvailable()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v2/user/list")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/account/login", new
        {
            account = "",
            password = ""
        })).StatusCode);
        await SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/unmarked")).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisabledOrDeletedUserLosesAccessEvenWithValidToken(bool delete)
    {
        await SignInAsync(LabPermissions.ReadPermissions);
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var user = await db.Users.SingleAsync();
        if (delete)
        {
            user.Delete();
        }
        else
        {
            db.Entry(user).Property(u => u.IsDisabled).CurrentValue = true;
        }
        await db.SaveChangesAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/unmarked")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/account/auth")).StatusCode);
    }

    [Fact]
    public async Task PermissionListUsesSubjectIdAndCurrentIntersectionWithTokenRoles()
    {
        var actor = await SignInAsync("Account/Auth", "User/List");
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var user = await db.Users.Include(u => u.Roles).SingleAsync();
        var later = new Role("later", "added after sign-in");
        later.AddAction("create", LabPermissions.CreateUsers);
        user.AddRole(later);
        await db.SaveChangesAsync();

        var summary = await _client.GetFromJsonAsync<JsonElement>("/api/v1/account/auth");
        Assert.Equal(actor.Roles.Single().Id, Assert.Single(summary.GetProperty("roles").EnumerateArray()).GetInt32());
        var actions = summary.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).ToArray();
        Assert.Contains(LabPermissions.ReadPermissions, actions);
        Assert.Contains(LabPermissions.ReadUsers, actions);
        Assert.DoesNotContain(LabPermissions.CreateUsers, actions);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync(Create, NewUser())).StatusCode);

        user.Roles.Remove(user.Roles.Single(r => r.Id == actor.Roles.Single().Id));
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/account/auth")).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoleRemovalRecordsAuthenticatedEditorOnlyWhenAllowed(bool allowed)
    {
        var actor = await SignInAsync(LabPermissions.UpdateUsers, allowed ? LabPermissions.AssignRoles : LabPermissions.ReadUsers);
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var target = new User("target", "unused", "v2", false, "", 31, 32, "old@example.org", "Original", "", "target");
        target.AddRole(new Role("member", "Member"));
        db.Users.Add(target);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var response = await _client.PostAsJsonAsync("/api/v1/user/modify-functional", new
        {
            account = "target",
            userName = "Updated",
            passowrd = "",
            telephone = "",
            email = "",
            roles = Array.Empty<int>()
        });

        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
        var saved = await db.Users.Include(user => user.Roles).SingleAsync(user => user.Account == "target");
        Assert.Equal(31, saved.CreatorId);
        Assert.Equal(allowed ? actor.Id : 32, saved.UpdaterId);
        Assert.Equal(allowed ? "Updated" : "Original", saved.Name);
        Assert.Equal(allowed ? 0 : 1, saved.Roles.Count);
    }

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

    [Theory]
    [InlineData("aggregation/register", LabPermissions.UpdateUsers)]
    [InlineData("composition/change-password", LabPermissions.UpdateUsers)]
    [InlineData("composition/change-password", LabPermissions.ResetPassword)]
    public async Task DemoAccountWritesRequireTheSameManagementPermissions(string action, string insufficientPermission)
    {
        var route = $"/api/v1/demo/{action}";
        using var anonymous = await _client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await SignInAsync(insufficientPermission);
        using var denied = await _client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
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
        await using var setup = _app.Services.CreateAsyncScope();
        var catalog = setup.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var role = new Role("member", "Member");
        catalog.Roles.Add(role);
        await catalog.SaveChangesAsync();
        var roleId = role.Id;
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
