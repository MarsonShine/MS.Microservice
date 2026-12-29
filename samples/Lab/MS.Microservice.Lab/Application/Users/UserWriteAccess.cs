using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Infrastructure.Applications.Users;

namespace MS.Microservice.Lab.Application.Users;

internal static class UserWriteAccess
{
    internal static readonly Error Forbidden = new("forbidden", "没有执行该用户管理操作的权限。");

    internal static async Task<bool> CanModifyAsync(
        CurrentUserResolver actor, int actorId, User existing, UserModifyCommand request)
    {
        if (actorId != existing.Id && !string.IsNullOrEmpty(request.Passowrd) &&
            !await actor.HasPermissionAsync(LabPermissions.ResetPassword))
        {
            return false;
        }

        return await CanAssignAsync(actor, existing.Roles, request.Roles);
    }

    internal static Task<bool> CanAssignAsync(CurrentUserResolver actor, IEnumerable<Role> existing, List<RoleDto> requested)
    {
        // 修改命令会替换整个集合。即使请求列表为空，也可能移除已有角色。
        var unchanged = existing.Select(role => role.Id).ToHashSet().SetEquals(requested.Select(role => role.Id));
        return unchanged ? Task.FromResult(true) : actor.HasPermissionAsync(LabPermissions.AssignRoles);
    }
}
