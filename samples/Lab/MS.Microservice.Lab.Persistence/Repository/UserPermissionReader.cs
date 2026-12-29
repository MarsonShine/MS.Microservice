using Microsoft.EntityFrameworkCore;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Persistence.EFCore.DbContext;

namespace MS.Microservice.Persistence.EFCore.Repository;

public sealed class UserPermissionReader(ActivationDbContext db) : IUserPermissionReader
{
    private IQueryable<User> ActiveUser(int userId)
        => db.Users.Where(user => user.Id == userId && !user.IsDisabled && user.DeletedAt == null);

    private IQueryable<Role> CurrentRoles(int userId, int[] roleIds)
        => ActiveUser(userId).SelectMany(user => user.Roles).Where(role => roleIds.Contains(role.Id));

    public Task<bool> IsActiveAsync(int userId, CancellationToken cancellationToken)
        => ActiveUser(userId).AnyAsync(cancellationToken);

    public Task<bool> IsSessionActiveAsync(int userId, long version, CancellationToken cancellationToken)
        => ActiveUser(userId).AnyAsync(user => user.TokenVersion == version, cancellationToken);

    public async Task<bool> HasPermissionAsync(int userId, int[] roleIds, string permission, CancellationToken cancellationToken)
    {
        if (LabPermissions.GetCode(permission) is { } code)
        {
            return await CurrentRoles(userId, roleIds)
                .AnyAsync(role => role.Actions.Any(action => action.Path == code), cancellationToken);
        }

        // 未登记的旧 Manage 路径沿用 OrdinalIgnoreCase，避免数据库排序规则改变匹配结果。
        var grants = await ReadAsync(userId, roleIds, cancellationToken);
        return grants.Actions.Contains(LabPermissions.Normalize(permission), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ActionResult> ReadAsync(int userId, int[] roleIds, CancellationToken cancellationToken)
    {
        var roles = await CurrentRoles(userId, roleIds)
            .Select(role => new { role.Id, Paths = role.Actions.Select(action => action.Path).ToArray() })
            .ToListAsync(cancellationToken);
        return new ActionResult(roles.Select(role => role.Id).ToArray(),
            roles.SelectMany(role => role.Paths).OfType<string>().ToArray());
    }
}
