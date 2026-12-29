using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Infrastructure.Applications.Users;

namespace MS.Microservice.Lab.Application.Users;

internal static class UserWriteAccess
{
    internal static readonly Error Forbidden = new("forbidden", "没有执行该用户管理操作的权限。");

    internal static async Task<bool> CanModifyAsync(
        CurrentUserResolver actor, IUserDomainService users, int actorId, User existing, UserModifyCommand request,
        CancellationToken cancellationToken)
    {
        var current = existing.Roles.Select(role => role.Id).ToHashSet();
        var requested = request.Roles.Select(role => role.Id).ToHashSet();
        var changeRoles = !current.SetEquals(requested);
        if (actorId == existing.Id)
        {
            return !changeRoles;
        }

        if (!string.IsNullOrEmpty(request.Passowrd) && !await actor.HasPermissionAsync(LabPermissions.ResetPassword))
        {
            return false;
        }

        if (changeRoles && !await actor.HasPermissionAsync(LabPermissions.AssignRoles))
        {
            return false;
        }

        // 同时保护原有和新选的管理角色，避免通过清空角色或重置密码接管管理员账号。
        current.UnionWith(requested);
        return current.Count == 0 || !await users.HasProtectedRolesAsync([.. current], cancellationToken);
    }

    internal static async Task<bool> CanAssignAsync(CurrentUserResolver actor, IUserDomainService users,
        List<RoleDto> requested, CancellationToken cancellationToken)
        => requested.Count == 0 || await actor.HasPermissionAsync(LabPermissions.AssignRoles) &&
            !await users.HasProtectedRolesAsync(requested.Select(role => role.Id).ToArray(), cancellationToken);
}
