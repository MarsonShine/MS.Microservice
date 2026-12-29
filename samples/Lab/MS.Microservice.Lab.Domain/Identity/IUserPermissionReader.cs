namespace MS.Microservice.Domain.Identity;

public interface IUserPermissionReader
{
    /// <summary>检查本地账号是否存在、未停用且未删除。</summary>
    Task<bool> IsActiveAsync(int userId, CancellationToken cancellationToken);

    /// <summary>读取令牌与当前账号共有的角色及其权限。无有效角色时返回空清单。</summary>
    Task<ActionResult> ReadAsync(int userId, int[] roleIds, CancellationToken cancellationToken);
}
