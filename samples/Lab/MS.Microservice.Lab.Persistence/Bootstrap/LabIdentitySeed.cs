using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Persistence.EFCore.DbContext;

namespace MS.Microservice.Lab.Persistence;

public static class LabIdentitySeed
{
    /// <summary>在独立的 Lab 库创建用户管理员。已有同名账号或角色时不改密码、不追加权限。</summary>
    public static async Task SeedAdminAsync(ActivationDbContext context, string password, CancellationToken cancellationToken = default)
    {
        const string account = "lab-admin";
        const string roleName = "lab-user-admin";
        if (string.IsNullOrWhiteSpace(password) || password.Length < 16)
        {
            throw new ArgumentException("Lab administrator password must contain at least 16 characters.", nameof(password));
        }

        await using var transaction = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
        var existing = await context.Users.IgnoreQueryFilters().Include(user => user.Roles)
            .SingleOrDefaultAsync(user => user.Account == account, cancellationToken);
        if (existing is not null || await context.Roles.AnyAsync(role => role.Name == roleName, cancellationToken))
        {
            if (existing?.Roles.Any(role => role.Name == roleName) == true)
            {
                return;
            }

            throw new InvalidOperationException("Reserved Lab administrator account or role is already in use.");
        }

        var admin = new Role(roleName, "Lab user administration");
        admin.AddAction("查看权限", LabPermissions.ReadPermissions);
        admin.AddAction("查看用户", LabPermissions.ReadUsers);
        admin.AddAction("创建用户", LabPermissions.CreateUsers);
        admin.AddAction("修改用户", LabPermissions.UpdateUsers);
        admin.AddAction("查看角色", LabPermissions.ReadRoles);
        admin.AddAction("分配角色", LabPermissions.AssignRoles);
        admin.AddAction("重置密码", LabPermissions.ResetPassword);
        var user = CreateUser(account, password);
        user.AddRole(admin);
        context.Users.Add(user);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static User CreateUser(string account, string password)
    {
        var user = new User(account, "", "", false, "", 0, 0, account + "@example.invalid", account, "lab:" + account, "lab:" + account)
        {
            CreatedAt = DateTime.UtcNow
        };
        user.SetPasswordHash(new PasswordHasher<User>().HashPassword(user, password));
        return user;
    }

    public static async Task SeedAsync(ActivationDbContext context, string operatorPassword, string readerPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(operatorPassword) || operatorPassword.Length < 16
            || string.IsNullOrWhiteSpace(readerPassword) || readerPassword.Length < 16)
        {
            throw new ArgumentException("Lab bootstrap passwords must contain at least 16 characters.");
        }

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var role = await context.Roles.Include(x => x.Actions).SingleOrDefaultAsync(x => x.Name == "lab-message-operator", cancellationToken);
        if (role is null)
        {
            role = new Role("lab-message-operator", "Lab message operations");
            role.AddAction("Message operations", LabPermissions.MessagingOperations);
            context.Roles.Add(role);
        }
        await AddIfMissing("lab-operator", operatorPassword, role);
        await AddIfMissing("lab-reader", readerPassword, null);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        async Task AddIfMissing(string account, string password, Role? assignedRole)
        {
            if (await context.Users.IgnoreQueryFilters().AnyAsync(x => x.Account == account, cancellationToken))
            {
                return;
            }

            var user = CreateUser(account, password);
            if (assignedRole is not null)
            {
                user.AddRole(assignedRole);
            }

            context.Users.Add(user);
        }
    }
}
