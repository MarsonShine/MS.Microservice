using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Events;
using MS.Microservice.Lab.Persistence;

namespace MS.Microservice.Lab.Tests;

public sealed class LabIdentitySeedTests
{
    private const string OperatorPassword = "operator-secret-for-tests";
    private const string ReaderPassword = "reader-secret-for-tests";

    [Fact]
    public async Task ExplicitBootstrapCreatesHashedUsersAndPreservesExistingCredentials()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = Context(connection);
        await context.Database.EnsureCreatedAsync();
        await LabIdentitySeed.SeedAsync(context, OperatorPassword, ReaderPassword);
        context.ChangeTracker.Clear();
        var user = await context.Users.Include(x => x.Roles).ThenInclude(x => x.Actions).SingleAsync(x => x.Account == "lab-operator");
        foreach (var entry in context.ChangeTracker.Entries())
        {
            foreach (var property in entry.Properties)
            {
                if (property.CurrentValue is string text && property.Metadata.GetMaxLength() is { } limit)
                {
                    Assert.InRange(text.Length, 0, limit);
                }
            }
        }

        var lookup = new MS.Microservice.Persistence.EFCore.Repository.UserRepository(context);
        Assert.Equal(user.Id, lookup.FindFzAccountId("lab:lab-operator"));
        Assert.Null(lookup.FindFzAccountId("absent"));
        Assert.Equal(2, await context.Users.Select(x => x.FzAccount).Distinct().CountAsync());
        var original = user.Password;
        Assert.True(user.HasModernPasswordHash());
        Assert.Equal(PasswordVerificationResult.Success, new PasswordHasher<User>().VerifyHashedPassword(user, user.Password!, OperatorPassword));
        Assert.Equal(LabPermissions.MessagingOperations, Assert.Single(Assert.Single(user.Roles).Actions).Path);
        await LabIdentitySeed.SeedAsync(context, "different-operator-password", "different-reader-password");
        Assert.Equal(2, await context.Users.CountAsync());
        Assert.Equal(1, await context.Roles.CountAsync());
        Assert.Equal(original, user.Password);
        Assert.Empty((await context.Users.Include(x => x.Roles).SingleAsync(x => x.Account == "lab-reader")).Roles);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("               ")]
    public async Task InvalidBootstrapSecretProducesNoUsers(string password)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = Context(connection);
        await context.Database.EnsureCreatedAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => LabIdentitySeed.SeedAsync(context, password, ReaderPassword));
        Assert.Empty(await context.Users.ToListAsync());
        Assert.Empty(await context.Roles.ToListAsync());
    }

    [Fact]
    public async Task RehashKeepsSessionsButCannotOverwriteAConcurrentPasswordReset()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = Context(connection);
        await context.Database.EnsureCreatedAsync();
        await LabIdentitySeed.SeedAsync(context, OperatorPassword, ReaderPassword);
        var service = new MS.Microservice.Domain.Services.UserDomainService(
            new MS.Microservice.Persistence.EFCore.Repository.UserRepository(context));
        var reader = (await service.FindForLoginAsync("lab-reader"))!;
        Assert.True(await service.UpdatePasswordHashAsync(reader, "upgraded"));
        Assert.Equal(0, reader.TokenVersion);

        await using var concurrent = Context(connection);
        var reset = new MS.Microservice.Domain.Services.UserDomainService(
            new MS.Microservice.Persistence.EFCore.Repository.UserRepository(concurrent));
        var changes = new User("lab-reader", "reset", "v2", false, "", 0, 0, "", "", "", "");
        Assert.True(await reset.UpdateUserAsync(changes));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.UpdatePasswordHashAsync(reader, "stale"));
        var saved = await context.Users.AsNoTracking().SingleAsync(user => user.Id == reader.Id);
        Assert.Equal("reset", saved.Password);
        Assert.Equal(1, saved.TokenVersion);
    }

    [Fact]
    public async Task LoadedUpdateUsesExistingRolesAndPreservesConcurrentChanges()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = Context(connection);
        await context.Database.EnsureCreatedAsync();
        await LabIdentitySeed.SeedAsync(context, OperatorPassword, ReaderPassword);
        context.Roles.Add(new Role("new-role", "replacement"));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var service = new MS.Microservice.Domain.Services.UserDomainService(
            new MS.Microservice.Persistence.EFCore.Repository.UserRepository(context));
        var roles = await service.GetAllRolesAsync();
        var existing = await service.FindAsync("lab-operator");
        Assert.NotNull(existing);
        var password = existing.Password;
        Assert.NotSame(existing.Roles.Single(), roles.Single(role => role.Id == existing.Roles.Single().Id));
        await using (var concurrent = Context(connection))
        {
            var other = await concurrent.Users.SingleAsync(user => user.Account == "lab-operator");
            other.SetPasswordHash("concurrent-hash");
            await concurrent.SaveChangesAsync();
        }

        var changes = new User("lab-operator", "", "", false, "", 0, 0, "", "updated", "", "");
        changes.AddRole(roles.Single(role => role.Name == "new-role"));
        Assert.True(await service.UpdateLoadedUserAsync(existing, changes));
        context.ChangeTracker.Clear();
        var saved = await context.Users.Include(user => user.Roles).SingleAsync(user => user.Account == "lab-operator");
        Assert.Equal("updated", saved.Name);
        Assert.NotEqual(password, saved.Password);
        Assert.Equal("concurrent-hash", saved.Password);
        Assert.Equal("new-role", Assert.Single(saved.Roles).Name);
        Assert.Equal(2, await context.Roles.CountAsync());
    }

    [Fact]
    public async Task DevelopmentSeedUsesGeneratedKeysAndIsIdempotent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = Context(connection);
        await context.Database.EnsureCreatedAsync();
        var env = NSubstitute.Substitute.For<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>();
        env.EnvironmentName = "Development";
        var seed = new MS.Microservice.Lab.Infrastructure.ActivationDbContextSeed();
        await seed.SeedAsync(context, env, null);
        await seed.SeedAsync(context, env, null);
        context.ChangeTracker.Clear();
        Assert.Equal(7, await context.Roles.CountAsync());
        Assert.Equal(20, await context.Actions.CountAsync());
        var external = await context.Roles.Include(role => role.Actions).SingleAsync(role => role.Name == "ExternalStaff");
        Assert.Equal(3, external.Actions.Count);
        Assert.Contains(external.Actions, action => action.Path == LabPermissions.ReadPermissions);
    }

    [Fact]
    public async Task AdminSeedIsExplicitIdempotentAndSeparateFromMessaging()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Context(connection);
        await db.Database.EnsureCreatedAsync();
        await LabIdentitySeed.SeedAsync(db, OperatorPassword, ReaderPassword);
        await LabIdentitySeed.SeedAdminAsync(db, "independent-test-admin-password");
        db.ChangeTracker.Clear();
        var admin = await db.Users.Include(u => u.Roles).ThenInclude(r => r.Actions).SingleAsync(u => u.Account == "lab-admin");
        var permissions = Assert.Single(admin.Roles).Actions.Select(action => action.Path).ToArray();
        Assert.Contains(LabPermissions.AssignRoles, permissions);
        Assert.Contains(LabPermissions.ResetPassword, permissions);
        Assert.DoesNotContain(LabPermissions.MessagingOperations, permissions);
        var hash = admin.Password;
        await LabIdentitySeed.SeedAdminAsync(db, "changed-test-admin-password");
        db.ChangeTracker.Clear();
        Assert.Equal(hash, (await db.Users.SingleAsync(u => u.Account == "lab-admin")).Password);
        Assert.Equal(3, await db.Users.CountAsync());
        Assert.Equal(2, await db.Roles.CountAsync());
    }

    [Fact]
    public async Task AdminSeedDoesNotPromoteAnExistingAccount()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Context(connection);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new User("lab-admin", "original", "v2", false, "", 1, 1, "", "Other", "other", ""));
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LabIdentitySeed.SeedAdminAsync(db, "independent-test-admin-password"));

        db.ChangeTracker.Clear();
        Assert.Empty(await db.Roles.ToListAsync());
        Assert.Equal("original", (await db.Users.SingleAsync()).Password);
    }

    [Fact]
    public async Task PermissionMigrationPreservesIdsGrantsAndUnknownPaths()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Context(connection);
        await db.Database.EnsureCreatedAsync();
        var role = new Role("editor", "Editor");
        role.AddAction("edit", "User/Modify");
        role.AddAction("custom", "/External/Custom/");
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        var id = role.Actions[0].Id;
        db.ChangeTracker.Clear();
        Assert.Equal(LabPermissions.UpdateUsers, await db.Actions.Where(a => a.Id == id).Select(a => a.Path).SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Actions SET Path = ' /uSeR/ModifyFunctional/ ' WHERE Id = {id}");

        Assert.Equal(1, await LabPermissionMigration.NormalizeAsync(db));
        Assert.Equal(0, await LabPermissionMigration.NormalizeAsync(db));

        db.ChangeTracker.Clear();
        var saved = await db.Roles.Include(r => r.Actions).SingleAsync();
        Assert.Contains(saved.Actions, a => a.Id == id && a.Path == LabPermissions.UpdateUsers);
        Assert.Contains(saved.Actions, a => a.Path == "/External/Custom/");
    }

    [Fact]
    public async Task ConflictingPermissionsAbortTheWholeMigrationBeforeWriting()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = Context(connection);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Actions (Name, Path) VALUES
                ('list', 'User/List'), ('first', 'User/Modify'), ('second', 'users.update')
            """);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LabPermissionMigration.NormalizeAsync(db));

        Assert.Contains(LabPermissions.UpdateUsers, error.Message);
        db.ChangeTracker.Clear();
        Assert.Equal("User/List", await db.Actions.Where(a => a.Name == "list").Select(a => a.Path).SingleAsync());
    }

    private static ActivationDbContext Context(SqliteConnection connection) => new(
        new DbContextOptionsBuilder<ActivationDbContext>().UseSqlite(connection).Options,
        Options.Create(new MsPlatformDbContextSettings()), new NoOpDomainEventDispatcher());
}
