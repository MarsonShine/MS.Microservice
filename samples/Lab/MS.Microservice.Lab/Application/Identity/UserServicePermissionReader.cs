using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Services.Interfaces;

namespace MS.Microservice.Lab.Application.Identity;

// 仅供旧构造函数读取权限。宿主用数据库投影，认证始终要求独立校验会话版本。
internal sealed class UserServicePermissionReader(IUserDomainService users) : IUserPermissionReader
{
    private async Task<User?> ActiveUserAsync(int userId, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(userId, cancellationToken);
        return user is { IsDisabled: false, DeletedAt: null } && user.Id == userId && !user.IsTransient() ? user : null;
    }

    public async Task<bool> IsActiveAsync(int userId, CancellationToken cancellationToken)
        => await ActiveUserAsync(userId, cancellationToken) is not null;

    public async Task<bool> HasPermissionAsync(int userId, int[] roleIds, string permission, CancellationToken cancellationToken)
        => (await ReadAsync(userId, roleIds, cancellationToken)).Actions.Contains(permission, StringComparer.Ordinal);

    public async Task<ActionResult> ReadAsync(int userId, int[] roleIds, CancellationToken cancellationToken)
    {
        var user = await ActiveUserAsync(userId, cancellationToken);
        var roles = user?.Roles.Where(role => roleIds.Contains(role.Id)).ToArray() ?? [];
        return new ActionResult(roles.Select(role => role.Id).ToArray(),
            roles.SelectMany(role => role.Actions).Select(action => action.Path).OfType<string>().ToArray());
    }
}
