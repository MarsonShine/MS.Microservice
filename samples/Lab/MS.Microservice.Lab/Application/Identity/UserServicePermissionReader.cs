using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Services.Interfaces;
using MS.Microservice.Domain.Identity;

namespace MS.Microservice.Lab.Application.Identity;

// 保留直接构造旧控制器和授权处理器的调用方式。Web 宿主注册的是数据库投影实现。
internal sealed class UserServicePermissionReader(IUserDomainService users) : IUserPermissionReader
{
    private readonly IUserDomainService _users = users ?? throw new ArgumentNullException(nameof(users));

    private async Task<User?> ActiveUserAsync(int userId, CancellationToken cancellationToken)
    {
        var user = await _users.GetUserAsync(userId, cancellationToken);
        return user is { IsDisabled: false, DeletedAt: null } && user.Id == userId && !user.IsTransient() ? user : null;
    }

    public async Task<bool> IsActiveAsync(int userId, CancellationToken cancellationToken)
        => await ActiveUserAsync(userId, cancellationToken) is not null;

    public async Task<bool> IsSessionActiveAsync(int userId, long version, CancellationToken cancellationToken)
        => (await ActiveUserAsync(userId, cancellationToken))?.TokenVersion == version;

    public async Task<bool> HasPermissionAsync(int userId, int[] roleIds, string permission, CancellationToken cancellationToken)
    {
        var grants = await ReadAsync(userId, roleIds, cancellationToken);
        return grants.Actions.Contains(LabPermissions.Normalize(permission), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ActionResult> ReadAsync(int userId, int[] roleIds, CancellationToken cancellationToken)
    {
        var user = await ActiveUserAsync(userId, cancellationToken);
        var roles = user?.Roles.Where(role => roleIds.Contains(role.Id)).ToArray() ?? [];
        return new ActionResult(roles.Select(role => role.Id).ToArray(),
            roles.SelectMany(role => role.Actions).Select(action => action.Path).OfType<string>().ToArray());
    }
}
