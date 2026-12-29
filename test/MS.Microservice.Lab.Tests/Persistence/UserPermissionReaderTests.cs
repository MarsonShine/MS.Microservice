using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using MS.Microservice.Domain;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Events;
using MS.Microservice.Lab.Persistence;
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
