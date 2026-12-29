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

    public Task<bool> HasPermissionAsync(int userId, int[] roleIds, string permission, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return LabPermissions.GetCode(permission) is { } code
            ? CurrentRoles(userId, roleIds).AnyAsync(role => role.Actions.Any(action => action.Path == code), cancellationToken)
            : Task.FromResult(false);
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
