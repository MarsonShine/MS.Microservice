using MS.Microservice.Core.Domain.Repository;
using MS.Microservice.Core.Dto;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Core.Functional;
using System.Linq.Expressions;

namespace MS.Microservice.Domain.Aggregates.IdentityModel.Repository
{
    public interface IUserAccountIdLookup
    {
        int? FindFzAccountId(string account);
    }

    public interface IUserRepository : IRepository<User>
    {
        /// <summary>读取指定角色及其管理权限标记。未找到的角色不返回，调用方须核对完整性。</summary>
        Task<List<RoleForAssignment>> GetRolesForAssignmentAsync(int[] roleIds, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<RoleForAssignment>());

        /// <summary>按账号读取可跟踪的用户和角色，用于登录或修改用户，不加载角色的动作集合。</summary>
        Task<User?> FindWithRolesAsync(string account, CancellationToken cancellationToken = default)
            => FindAsync(user => user.Account == account, cancellationToken);

        /// <summary>按账号读取验密和签发令牌所需的用户与角色，调用方不应依赖角色的动作集合。</summary>
        Task<User?> FindForLoginAsync(string account, CancellationToken cancellationToken = default)
            => FindAsync(user => user.Account == account, cancellationToken);

        /// <summary>检查是否存在符合条件的用户，无需加载用户和角色。</summary>
        async Task<bool> AnyAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
            => await FindAsync(predicate, cancellationToken) is not null;

        /// <summary>原子递增账号的会话版本。没有可更新的账号时返回 false。</summary>
        Task<bool> RevokeSessionsAsync(int userId, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        Task<User?> GetAsync(int userId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 函数式版本的查询接口：用 Option 替代裸 null，显式表达“可能不存在”。
        /// </summary>
        Task<Option<User>> FindOptionAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default);

        Task<User?> FindAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default);
        Task<Either<Error, User>> InsertEitherAsync(User user, CancellationToken cancellationToken = default);
        Task<Result<User>> InsertResultAsync(User user, CancellationToken cancellationToken = default);
        Task<User> InsertAsync(User user, CancellationToken cancellationToken = default);
        Task<User> UpdateAsync(User user, CancellationToken cancellationToken = default);
        Task<List<Role>> GetAllRoleAsync(CancellationToken cancellationToken = default);

        ICollection<Role> ResolveExistingRoles(ICollection<Role> roles) => roles;
    }
}
