using MS.Microservice.Core.Dto;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Core.Functional;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MS.Microservice.Domain.Services.Interfaces
{
    public interface IUserDomainService
    {
        Task<Either<Error, bool>> CreateUserEitherAsync(User user, CancellationToken cancellationToken = default);
        Task<Result<bool>> CreateUserResultAsync(User user, CancellationToken cancellationToken = default);
        Task<bool> CreateUserAsync(User user, CancellationToken cancellationToken = default);
        /// <summary>注销该账号的所有会话。账号已删除或不存在时返回 false。</summary>
        Task<bool> RevokeSessionsAsync(int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        Task<bool> DeleteUserAsync(int userId, CancellationToken cancellationToken = default);
        Task<User?> GetUserAsync(int userId, CancellationToken cancellationToken = default);
        Task<bool> UpdatePasswordHashAsync(User user, string passwordHash, CancellationToken cancellationToken = default);
        Task<bool> UpdateUserAsync(User user, CancellationToken cancellationToken = default);
        Task<bool> UpdateLoadedUserAsync(User existing, User changes, CancellationToken cancellationToken = default)
            => UpdateUserAsync(changes, cancellationToken);
        Task<List<Role>> GetAllRolesAsync(CancellationToken cancellationToken = default);

        /// <summary>读取指定角色及其管理权限标记。未找到的角色不返回，调用方须核对完整性。</summary>
        Task<List<RoleForAssignment>> GetRolesForAssignmentAsync(int[] roleIds, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<RoleForAssignment>());

        /// <summary>按账号读取可跟踪的用户和角色，用于登录或修改用户，不加载角色的动作集合。</summary>
        Task<User?> FindWithRolesAsync(string account, CancellationToken cancellationToken = default)
            => FindAsync(account, cancellationToken);

        /// <summary>按账号查找登录用户，保留密码升级所需的实体及签发令牌所需的角色。</summary>
        Task<User?> FindForLoginAsync(string account, CancellationToken cancellationToken = default)
            => FindAsync(account, cancellationToken);

        Task<User?> FindAsync(string account, CancellationToken cancellationToken = default);


        Task<User?> FindFzAccountAsync(string fzAccount, CancellationToken cancellationToken = default);

    }
}
