using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Persistence.EFCore.DbContext;

namespace MS.Microservice.Persistence.EFCore.Repository;

public sealed class UserPermissionReader(ActivationDbContext db) : IUserPermissionReader
{
    private readonly RolePermissionCache? _cache;
    private Session? _session;

    private sealed record Session(int UserId, Guid Revision, int[] RoleIds);

    internal UserPermissionReader(ActivationDbContext db, RolePermissionCache cache) : this(db)
    {
        _cache = cache;
    }

    private IQueryable<Guid> Revisions => db.Database.SqlQuery<Guid>(
        $"""SELECT "Revision" AS "Value" FROM fz_platform_activation."RolePermissionRevision" """);

    private IQueryable<User> ActiveUser(int userId)
        => db.Users.Where(user => user.Id == userId && !user.IsDisabled && user.DeletedAt == null);

    private IQueryable<Role> CurrentRoles(int userId, int[] roleIds)
        => ActiveUser(userId).SelectMany(user => user.Roles).Where(role => roleIds.Contains(role.Id));

    public Task<bool> IsActiveAsync(int userId, CancellationToken cancellationToken)
        => ActiveUser(userId).AnyAsync(cancellationToken);

    public async Task<bool> IsSessionActiveAsync(int userId, long version, CancellationToken cancellationToken)
    {
        _session = null;
        var users = ActiveUser(userId).Where(user => user.TokenVersion == version);
        if (_cache is null || !db.Database.IsNpgsql())
        {
            return await users.AnyAsync(cancellationToken);
        }

        // 和会话检查共用一次查询。成员关系只在本次请求内有效，不能随角色权限一起缓存。
        var revisions = Revisions;
        _session = await users.Select(user => new Session(user.Id, revisions.First(),
                db.Set<UserRole>().Where(link => link.UserId == user.Id)
                    .GroupBy(link => link.UserId)
                    .Select(links => EF.Functions.ArrayAgg(links.Select(link => link.RoleId)))
                    .FirstOrDefault() ?? Array.Empty<int>()))
            .SingleOrDefaultAsync(cancellationToken);
        return _session is not null;
    }

    public async Task<bool> HasPermissionAsync(int userId, int[] roleIds, string permission, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (LabPermissions.GetCode(permission) is not { } code)
        {
            return false;
        }

        var cached = await GetPermissionsAsync(userId, roleIds, cancellationToken);
        return cached is not null
            ? cached.Values.Any(permissions => permissions.Contains(code))
            : await CurrentRoles(userId, roleIds).AnyAsync(role => role.Actions.Any(action => action.Path == code), cancellationToken);
    }

    public async Task<ActionResult> ReadAsync(int userId, int[] roleIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cached = await GetPermissionsAsync(userId, roleIds, cancellationToken);
        if (cached is not null)
        {
            return new ActionResult([.. cached.Keys], [.. cached.Values.SelectMany(paths => paths)]);
        }

        var roles = await CurrentRoles(userId, roleIds)
            .Select(role => new { role.Id, Paths = role.Actions.Select(action => action.Path).ToArray() })
            .ToListAsync(cancellationToken);
        return new ActionResult(roles.Select(role => role.Id).ToArray(),
            roles.SelectMany(role => role.Paths).OfType<string>().ToArray());
    }

    private async Task<Dictionary<int, FrozenSet<string>>?> GetPermissionsAsync(
        int userId, int[] roleIds, CancellationToken cancellationToken)
    {
        if (_cache is null || _session is not { } session || session.UserId != userId)
        {
            return null;
        }

        var result = new Dictionary<int, FrozenSet<string>>();
        var missing = new List<int>();
        foreach (var id in session.RoleIds.Intersect(roleIds))
        {
            if (_cache.Get(session.Revision, id) is { } permissions)
            {
                result.Add(id, permissions);
            }
            else
            {
                missing.Add(id);
            }
        }

        if (missing.Count == 0)
        {
            return result;
        }

        // 同一次 SQL 读取权限并核对版本。认证后发生变更时，改用实时查询，避免把新权限写进旧版本。
        var revisions = Revisions;
        var rows = await db.Roles.Where(role => missing.Contains(role.Id) && revisions.Any(value => value == session.Revision))
            .Select(role => new { role.Id, Paths = role.Actions.Select(action => action.Path).ToArray() })
            .ToListAsync(cancellationToken);
        if (rows.Count != missing.Count)
        {
            _session = null;
            return null;
        }

        foreach (var row in rows)
        {
            result.Add(row.Id, _cache.Store(session.Revision, row.Id, row.Paths.OfType<string>()));
        }

        return result;
    }
}
