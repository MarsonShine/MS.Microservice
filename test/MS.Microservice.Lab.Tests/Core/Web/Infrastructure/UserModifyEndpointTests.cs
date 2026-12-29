using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MS.Microservice.Domain;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Events;
using MS.Microservice.Domain.Identity.Token;
using MS.Microservice.Lab.AutofacModules.Extensions;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Hosting;
using MS.Microservice.Lab.Infrastructure.Extensions;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Persistence.EFCore.Repository;

namespace MS.Microservice.Core.Tests.Web.Infrastructure;

public sealed class UserModifyEndpointTests
{
    [Theory]
    [InlineData("modify")]
    [InlineData("modify-functional")]
    public async Task BothEndpointsApplyTheSameRulesAndSaveTheAuthenticatedEditor(string route)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Configuration["LabTokenIssuer:SigningKey"] = "only-used-by-the-local-command-test";
        builder.Configuration["ConnectionStrings:ActivationReaderConnection"] = "Host=localhost;Database=unused";
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        LabMessaging.Configure(builder);
        builder.Services.AddControllers().AddApplicationPart(typeof(UserController).Assembly);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddCustomConfiguration(builder.Configuration);
        builder.Services.AddCustomAuthentication(builder.Configuration);
        builder.Services.AddDbContext<ActivationDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddScoped<IDomainEventDispatcher, NoOpDomainEventDispatcher>();
        builder.Services.AddScoped<IUserRepository, UserRepository>();
        builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory())
            .ConfigureContainer<ContainerBuilder>(container => container.RegisterPlatformAutofacModule(builder.Configuration));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        using var client = app.GetTestClient();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ActivationDbContext>();
        await db.Database.EnsureCreatedAsync();
        var role = new Role("editor", "Editor");
        role.AddAction("update", LabPermissions.UpdateUsers);
        var editor = new User("editor", "", "", false, "", 1, 1, "", "Editor", "editor", "editor");
        editor.AddRole(role);
        var target = new User("target", "", "", false, "", 31, 32, "", "Before", "target", "target");
        target.AddRole(new Role("member", "Member"));
        var protectedRole = new Role("support", "Support");
        protectedRole.AddAction("reset", LabPermissions.ResetPassword);
        var support = new User("support", "", "", false, "", 31, 32, "", "Support", "support", "support");
        support.AddRole(protectedRole);
        db.Users.AddRange(editor, target, support);
        await db.SaveChangesAsync();
        var token = await scope.ServiceProvider.GetRequiredService<ITokenGenerator>().Generate(editor);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var path = $"/api/v1/user/{route}";
        async Task<HttpStatusCode> ModifyAsync(string account, string email = "", int? roleId = null)
        {
            using var response = await client.PostAsJsonAsync(path, new
            {
                account,
                userName = "After",
                passowrd = "",
                telephone = "",
                email,
                roles = roleId is null ? Array.Empty<object>() : [new RoleDto { Id = roleId.Value }]
            });
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.BadRequest, await ModifyAsync("target", "invalid"));
        Assert.Equal(HttpStatusCode.NotFound, await ModifyAsync("missing"));
        Assert.Equal(HttpStatusCode.NotFound, await ModifyAsync("missing", roleId: int.MaxValue));
        Assert.Equal(HttpStatusCode.Forbidden, await ModifyAsync("target", roleId: int.MaxValue));
        Assert.Equal(HttpStatusCode.Forbidden, await ModifyAsync("target"));
        var before = await db.Users.AsNoTracking().Include(u => u.Roles).SingleAsync(u => u.Id == target.Id);
        Assert.Single(before.Roles);
        Assert.Equal("Before", before.Name);
        Assert.Equal(32, before.UpdaterId);

        role.AddAction("assign", LabPermissions.AssignRoles);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await ModifyAsync("target", roleId: role.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await ModifyAsync("support"));
        Assert.Equal(HttpStatusCode.Forbidden, await ModifyAsync("support", roleId: protectedRole.Id));
        var guarded = await db.Users.AsNoTracking().Include(u => u.Roles).SingleAsync(u => u.Id == support.Id);
        Assert.Equal(protectedRole.Id, Assert.Single(guarded.Roles).Id);
        Assert.Equal("Support", guarded.Name);
        Assert.Equal(HttpStatusCode.BadRequest, await ModifyAsync("target", roleId: int.MaxValue));
        var incomplete = new Dictionary<string, object?>
        {
            ["account"] = "target",
            ["userName"] = "After",
            ["passowrd"] = "",
            ["telephone"] = "",
            ["email"] = ""
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, incomplete)).StatusCode);
        incomplete["roles"] = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, incomplete)).StatusCode);
        incomplete["roles"] = new object?[] { null };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, incomplete)).StatusCode);

        var unchanged = await db.Users.AsNoTracking().Include(u => u.Roles).SingleAsync(u => u.Id == target.Id);
        Assert.Single(unchanged.Roles);
        Assert.Equal("Before", unchanged.Name);
        Assert.Equal(HttpStatusCode.OK, await ModifyAsync("target"));
        var after = await db.Users.AsNoTracking().Include(u => u.Roles).SingleAsync(u => u.Id == target.Id);
        Assert.Empty(after.Roles);
        Assert.Equal("After", after.Name);
        Assert.Equal(editor.Id, after.UpdaterId);
    }
}
