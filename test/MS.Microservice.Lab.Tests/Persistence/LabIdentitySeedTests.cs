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
        Assert.Contains(external.Actions, action => action.Path == "Account/Auth");
    }

    private static ActivationDbContext Context(SqliteConnection connection) => new(
        new DbContextOptionsBuilder<ActivationDbContext>().UseSqlite(connection).Options,
        Options.Create(new MsPlatformDbContextSettings()), new NoOpDomainEventDispatcher());
}
