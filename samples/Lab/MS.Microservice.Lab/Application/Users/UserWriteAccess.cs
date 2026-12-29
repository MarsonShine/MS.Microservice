using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Infrastructure.Applications.Users;

namespace MS.Microservice.Lab.Application.Users;

internal static class UserWriteAccess
{
    internal static readonly Error Forbidden = new("forbidden", "没有执行该用户管理操作的权限。");

    internal static Error InvalidRoles() => Error.Validation("角色校验失败", ["传入的角色 Id 在系统中不存在。"]);

    internal static bool RolesExist(List<RoleDto> requested, IReadOnlyCollection<Role> roles)
    {
        var ids = roles.Select(role => role.Id).ToHashSet();
        return requested.All(role => ids.Contains(role.Id));
    }

    internal static async Task<Either<Error, List<Role>>> ResolveRolesAsync(
        CurrentUserResolver actor, IUserDomainService users, int actorId, User? existing,
        List<RoleDto> requested, CancellationToken cancellationToken)
    {
        var selected = requested.Select(role => role.Id).ToHashSet();
        var current = existing?.Roles.Select(role => role.Id).ToHashSet() ?? [];
        var changed = !current.SetEquals(selected);
        if (existing is not null && actorId == existing.Id)
        {
            return changed ? F.Left(Forbidden) : F.Right(existing.Roles.ToList());
        }

        if (changed && !await actor.HasPermissionAsync(LabPermissions.AssignRoles))
        {
            return F.Left(Forbidden);
        }

        // 同时检查原有和新选的角色，防止通过清空角色或重置密码接管管理员账号。
        current.UnionWith(selected);
        if (current.Count == 0)
        {
            return F.Right(new List<Role>());
        }

        List<RoleForAssignment> lookup;
        try
        {
            lookup = await users.GetRolesForAssignmentAsync([.. current], cancellationToken);
        }
        // 建号接口把角色读取取消也表示为 user.roles，修改接口则向调用方传递取消。
        catch (Exception error) when (existing is null || error is not OperationCanceledException)
        {
            return F.Left(Error.FromException(error, "user.roles"));
        }

        if (lookup.Any(row => row.IsProtected))
        {
            return F.Left(Forbidden);
        }

        var roles = lookup.Select(row => row.Role).Where(role => selected.Contains(role.Id)).ToList();
        return roles.Count == selected.Count && lookup.Count == current.Count
            ? F.Right(roles)
            : F.Left(InvalidRoles());
    }
}
