using System.Data.Common;
using Microsoft.Data.Sqlite;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using MS.Microservice.Domain;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Events;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Lab.Persistence;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.Lab.Infrastructure.Extensions;
using MS.Microservice.Core.Identity;
using MS.Microservice.Core.Tests.Web.Infrastructure;
using MS.Microservice.Domain.Services;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Identity;
using MS.Microservice.Lab.Application.Users;
using MS.Microservice.Lab.Infrastructure.Applications.Users;
using NSubstitute;
using MS.Microservice.Persistence.EFCore.DbContext;
using MS.Microservice.Persistence.EFCore.Repository;

namespace MS.Microservice.Lab.Tests;

public sealed class UserPermissionReaderTests
{
    [Fact]
    public async Task SingleDecisionUsesOneScalarQueryAndRequiresTheSameRole()
    {
        var commands = new CommandLog();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Context(connection, commands);
        await db.Database.EnsureCreatedAsync();
        var user = new User("editor", "unused", "v2", false, "", 1, 1, "", "Editor", "editor", "");
        var editor = new Role("editor", "Editor");
        editor.AddAction("edit", " /UsEr/Modify/ ");
        var reader = new Role("reader", "Reader");
        reader.AddAction("list", LabPermissions.ReadUsers);
        user.Roles.Add(editor);
        user.Roles.Add(reader);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        commands.Sql.Clear();
        var permissions = new UserPermissionReader(db);

        Assert.True(await permissions.HasPermissionAsync(user.Id, [editor.Id], LabPermissions.UpdateUsers, default));
        var sql = Assert.Single(commands.Sql);
        Assert.Contains("EXISTS", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", sql);
        Assert.DoesNotContain("Salt", sql);
        Assert.False(await permissions.HasPermissionAsync(user.Id, [reader.Id], LabPermissions.UpdateUsers, default));
        Assert.False(await permissions.HasPermissionAsync(user.Id, [], LabPermissions.UpdateUsers, default));
        Assert.False(await permissions.HasPermissionAsync(user.Id + 1, [editor.Id], LabPermissions.UpdateUsers, default));

        commands.Sql.Clear();
        var summary = await permissions.ReadAsync(user.Id, [reader.Id], default);
        Assert.Equal([reader.Id], summary.Roles);
        Assert.Equal([LabPermissions.ReadUsers], summary.Actions);
        Assert.DoesNotContain("Password", Assert.Single(commands.Sql));
        Assert.Empty(db.ChangeTracker.Entries());

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            permissions.HasPermissionAsync(user.Id, [editor.Id], LabPermissions.UpdateUsers, cancelled.Token));
    }

    [Theory]
    [InlineData("User/Modify")]
    [InlineData(" /User/ModifyFunctional/ ")]
    [InlineData("USERS.UPDATE")]
    public async Task PermissionListAndDecisionRequireTheSameStoredCodeBeforeAndAfterMigration(string legacy)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var commands = new CommandLog();
        await using var db = Context(connection, commands);
        await db.Database.EnsureCreatedAsync();
        var user = new User("editor", "", "", false, "", 1, 1, "", "Editor", "editor", "");
        var role = new Role("editor", "Editor");
        role.AddAction("edit", LabPermissions.UpdateUsers);
        role.AddAction("external", "Unknown/Operation");
        user.AddRole(role);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Actions SET Path = {legacy} WHERE Name = 'edit'");
        var reader = new UserPermissionReader(db);
        int[] roleIds = [role.Id];

        Assert.False(await reader.HasPermissionAsync(user.Id, roleIds, LabPermissions.UpdateUsers, default));
        Assert.Empty((await reader.ReadAsync(user.Id, roleIds, default)).Actions);
        commands.Sql.Clear();
        Assert.False(await reader.HasPermissionAsync(user.Id, roleIds, "Unknown/Operation", default));
        Assert.Empty(commands.Sql);

        Assert.Equal(1, await LabPermissionMigration.NormalizeAsync(db));
        Assert.True(await reader.HasPermissionAsync(user.Id, roleIds, LabPermissions.UpdateUsers, default));
        Assert.Equal([LabPermissions.UpdateUsers], (await reader.ReadAsync(user.Id, roleIds, default)).Actions);
        Assert.True(await db.Actions.AnyAsync(a => a.Path == "Unknown/Operation"));
    }

    [Fact]
    public async Task LoginLoadsRolesWithoutActionsAndPreservesPasswordUpgrade()
    {
        var commands = new CommandLog();
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Context(connection, commands);
        await db.Database.EnsureCreatedAsync();
        var user = new User("operator", "old-hash", "salt", false, "", 1, 1, "", "Operator", "operator", "");
        var role = new Role("operator", "Operator");
        role.AddAction("messages", LabPermissions.MessagingOperations);
        user.AddRole(role);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        commands.Sql.Clear();

        var repository = new UserRepository(db);
        var login = await repository.FindForLoginAsync("operator");
        Assert.NotNull(login);
        Assert.Equal(role.Id, Assert.Single(login.Roles).Id);
        Assert.DoesNotContain("Actions", Assert.Single(commands.Sql));
        login.SetPasswordHash("new-hash");
        await repository.UpdateAsync(login);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var saved = await repository.GetAsync(user.Id);
        Assert.NotNull(saved);
        Assert.Equal("new-hash", saved.Password);
        Assert.Equal(LabPermissions.MessagingOperations, Assert.Single(Assert.Single(saved.Roles).Actions).Path);
    }

    [Fact]
    public async Task LogoutDoesNotLoadUserOrOverwriteAnotherRevocation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var commands = new CommandLog();
        await using var db = Context(connection, commands);
        await db.Database.EnsureCreatedAsync();
        var user = new User("editor", "hash", "v2", false, "", 1, 1, "", "Editor", "editor", "");
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        commands.Sql.Clear();
        var users = new UserDomainService(new UserRepository(db));

        Assert.True(await users.RevokeSessionsAsync(user.Id));
        Assert.True(await users.RevokeSessionsAsync(user.Id));
        Assert.False(await users.RevokeSessionsAsync(user.Id + 1));

        Assert.Empty(commands.Sql);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(2, await db.Users.Select(u => u.TokenVersion).SingleAsync());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task CreatingUsersReadsOnlyRequestedRolesAndAccountExistence(bool assign, int expectedReads)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var commands = new CommandLog();
        await using var db = Context(connection, commands);
        await db.Database.EnsureCreatedAsync();
        var member = new Role("member", "Member");
        db.Roles.AddRange(member, new Role("other", "Other"));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        commands.Sql.Clear();
        var users = new UserDomainService(new UserRepository(db));
        var password = Substitute.For<IUserPasswordService>();
        password.HashPassword(Arg.Any<User>(), "Password123").Returns("hash");
        var create = new UserCreateAppService(users, Editor(), password);
        var request = new UserCreatedCommand("target", "Target", Convert.ToBase64String("Password123"u8),
            "13800138000", "u@example.com", assign ? [new RoleDto { Id = member.Id, Name = "ignored" }, new RoleDto { Id = member.Id }] : []);

        var result = await create.CreateAsync(request);

        Assert.True(result.IsRight);
        var reads = commands.Sql.Where(sql => sql.StartsWith("SELECT", StringComparison.Ordinal)).ToArray();
        Assert.Equal(expectedReads, reads.Length);
        Assert.All(reads, sql => Assert.DoesNotContain("Password", sql));
        if (assign)
        {
            Assert.Contains("WHERE", Assert.Single(reads, sql => sql.Contains("\"Roles\"", StringComparison.Ordinal)));
            Assert.Equal("member", Assert.Single(db.Roles.Local).Name);
        }
        db.ChangeTracker.Clear();
        var saved = await db.Users.Include(u => u.Roles).SingleAsync();
        Assert.Equal(assign ? [member.Id] : Array.Empty<int>(), saved.Roles.Select(role => role.Id));
        Assert.Equal(2, await db.Roles.CountAsync());
    }

    [Fact]
    public async Task EditingUsesOneTrackedTargetAndOneBoundedRoleQueryWithoutLoadingActions()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var commands = new CommandLog();
        await using var db = Context(connection, commands);
        await db.Database.EnsureCreatedAsync();
        var original = new Role("original", "Original");
        original.AddAction("view", LabPermissions.ReadUsers);
        var next = new Role("member", "Member");
        var user = new User("target", "hash", "v2", false, "", 1, 1, "", "Target", "target", "");
        user.AddRole(original);
        db.Users.Add(user);
        db.Roles.AddRange(next, new Role("other", "Other"));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        commands.Sql.Clear();
        var service = new UserModifyAppService(new UserDomainService(new UserRepository(db)), Editor(), Substitute.For<IUserPasswordService>());
        var request = new UserModifyCommand("target", "Updated", "", "13800138000", "", [new RoleDto { Id = next.Id }]);

        var result = await service.ModifyAsync(request);

        Assert.True(result.IsRight);
        var reads = commands.Sql.Where(sql => sql.StartsWith("SELECT", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, reads.Length);
        Assert.DoesNotContain("Actions", reads[0]);
        Assert.Contains("EXISTS", reads[1]);
        Assert.Contains("WHERE", reads[1]);
        Assert.Contains("EXISTS", reads[2]);
        Assert.DoesNotContain("Roles", reads[2]);
        Assert.Empty(db.Actions.Local);
        Assert.Equal(next.Id, Assert.Single(Assert.Single(db.Users.Local).Roles).Id);
    }

    [LabDatabaseFact]
    public async Task OnlyPolicyEndpointsLoadTheRoleSnapshotWhenCachingIsEnabled()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("LAB_RBAC_TEST_CONNECTION"));
        Assert.StartsWith("ms_lab_", connection.Database);
        var commands = new CommandLog();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        configuration["LabAuthorization:CacheRolePermissions"] = "true";
        configuration["LabTokenIssuer:SigningKey"] = "local-role-cache-registration-test";
        var services = new ServiceCollection();
        services.AddHttpContextAccessor();
        services.AddScoped<IDomainEventDispatcher, NoOpDomainEventDispatcher>();
        services.AddDbContext<ActivationDbContext>(options =>
            options.UseNpgsql(connection.ConnectionString).AddInterceptors(commands));
        services.AddCustomAuthentication(configuration);
        await using var provider = services.BuildServiceProvider();
        var accessor = provider.GetRequiredService<IHttpContextAccessor>();
        await using var setup = provider.CreateAsyncScope();
        var db = setup.ServiceProvider.GetRequiredService<ActivationDbContext>();
        var user = await db.Users.Include(item => item.Roles).SingleAsync(item => item.Account == "lab-operator");

        var roleIds = user.Roles.Select(role => role.Id).ToArray();
        foreach (var (policy, expectedReads) in new (string?, int)[]
        {
            (null, 2),
            ("LabMessagingOperations", 2),
            ("LabMessagingOperations", 1)
        })
        {
            await using var scope = provider.CreateAsyncScope();
            var http = new DefaultHttpContext();
            var metadata = new EndpointMetadataCollection(new AuthorizeAttribute
            {
                Policy = policy
            });
            http.SetEndpoint(new Endpoint(null, metadata, "test"));
            accessor.HttpContext = http;
            commands.Sql.Clear();
            var reader = scope.ServiceProvider.GetRequiredService<IUserPermissionReader>();
            Assert.True(await reader.IsSessionActiveAsync(user.Id, user.TokenVersion, default));
            var query = Assert.Single(commands.Sql);
            Assert.Equal(policy is not null, query.Contains("RolePermissionRevision", StringComparison.Ordinal));
            Assert.True(await reader.HasPermissionAsync(user.Id, roleIds, LabPermissions.MessagingOperations, default));
            Assert.Equal(expectedReads, commands.Sql.Count);
        }
    }

    [LabDatabaseFact]
    public async Task RoleCacheSharesGrantsButChecksMembershipAndRevisionOnEveryRequest()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("LAB_RBAC_TEST_CONNECTION"));
        Assert.StartsWith("ms_lab_", connection.Database);
        var commands = new CommandLog();
        await using var db = new ActivationDbContext(
            new DbContextOptionsBuilder<ActivationDbContext>().UseNpgsql(connection.ConnectionString).AddInterceptors(commands).Options,
            Options.Create(new MsPlatformDbContextSettings()), new NoOpDomainEventDispatcher());
        await using var transaction = await db.Database.BeginTransactionAsync();
        var editor = new Role("editor", "Editor");
        editor.AddAction("edit", LabPermissions.UpdateUsers);
        var reader = new Role("reader", "Reader");
        reader.AddAction("list", LabPermissions.ReadUsers);
        var first = new User("cache-a", "", "", false, "", 1, 1, "", "A", "cache-a", "");
        var second = new User("cache-b", "", "", false, "", 1, 1, "", "B", "cache-b", "");
        first.Roles.Add(reader);
        first.Roles.Add(editor);
        second.Roles.Add(reader);
        db.Users.AddRange(first, second);
        await db.SaveChangesAsync();
        using var cache = new RolePermissionCache();
        using var otherNode = new RolePermissionCache();

        async Task<UserPermissionReader> Request(User user, RolePermissionCache node)
        {
            commands.Sql.Clear();
            var permissions = new UserPermissionReader(db, node);
            Assert.True(await permissions.IsSessionActiveAsync(user.Id, user.TokenVersion, default));
            var sql = Assert.Single(commands.Sql);
            Assert.Contains("array_agg", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Password", sql);
            return permissions;
        }

        var cold = await Request(first, cache);
        Assert.True(await cold.HasPermissionAsync(first.Id, [editor.Id, reader.Id], LabPermissions.UpdateUsers, default));
        Assert.Equal(2, commands.Sql.Count);
        Assert.False(await cold.HasPermissionAsync(first.Id, [reader.Id], LabPermissions.UpdateUsers, default));
        Assert.Equal(2, commands.Sql.Count);

        var warm = await Request(second, cache);
        var summary = await warm.ReadAsync(second.Id, [editor.Id, reader.Id], default);
        Assert.Equal([reader.Id], summary.Roles);
        Assert.Equal([LabPermissions.ReadUsers], summary.Actions);
        Assert.False(await warm.HasPermissionAsync(second.Id, [editor.Id], LabPermissions.UpdateUsers, default));
        Assert.DoesNotContain("RoleActions", Assert.Single(commands.Sql));
        Assert.False(await warm.IsSessionActiveAsync(second.Id, second.TokenVersion + 1, default));

        var remote = await Request(second, otherNode);
        Assert.True(await remote.HasPermissionAsync(second.Id, [reader.Id], LabPermissions.ReadUsers, default));
        second.Roles.Clear();
        await db.SaveChangesAsync();
        warm = await Request(second, cache);
        Assert.False(await warm.HasPermissionAsync(second.Id, [reader.Id], LabPermissions.ReadUsers, default));
        Assert.Single(commands.Sql);

        // 模拟会话已检查、尚未填充缓存时，另一条写入路径直接修改了权限码。
        using var empty = new RolePermissionCache();
        var racing = await Request(first, empty);
        var actionId = reader.Actions.Single().Id;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE fz_platform_activation."Actions" SET "Path" = {LabPermissions.ReadRoles} WHERE "Id" = {actionId}""");
        Assert.False(await racing.HasPermissionAsync(first.Id, [reader.Id], LabPermissions.ReadUsers, default));
        remote = await Request(first, otherNode);
        Assert.False(await remote.HasPermissionAsync(first.Id, [reader.Id], LabPermissions.ReadUsers, default));
        Assert.True(await remote.HasPermissionAsync(first.Id, [reader.Id], LabPermissions.ReadRoles, default));

        reader.Actions.Clear();
        await db.SaveChangesAsync();
        warm = await Request(first, otherNode);
        Assert.Empty((await warm.ReadAsync(first.Id, [reader.Id], default)).Actions);
        Assert.Equal(2, commands.Sql.Count);
        warm = await Request(first, otherNode);
        Assert.False(await warm.HasPermissionAsync(first.Id, [reader.Id], LabPermissions.ReadRoles, default));
        Assert.Single(commands.Sql);
        await transaction.RollbackAsync();
    }

    private static CurrentUserResolver Editor()
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtClaimTypes.Id, "7")], "test"))
        });
        return RoleAssignmentTests.CreateResolver(accessor);
    }

    private static ActivationDbContext Context(SqliteConnection connection, CommandLog commands)
        => new(new DbContextOptionsBuilder<ActivationDbContext>().UseSqlite(connection).AddInterceptors(commands).Options,
            Options.Create(new MsPlatformDbContextSettings()), new NoOpDomainEventDispatcher());

    private sealed class CommandLog : DbCommandInterceptor
    {
        internal List<string> Sql { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Sql.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
