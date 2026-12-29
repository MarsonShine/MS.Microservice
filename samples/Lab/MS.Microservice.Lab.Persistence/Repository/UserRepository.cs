using Microsoft.EntityFrameworkCore;
using MS.Microservice.Core.Domain.Repository;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Functional;
using MS.Microservice.Core.Extension;
using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Domain.Identity;
using MS.Microservice.Domain.Aggregates.IdentityModel.Repository;
using MS.Microservice.Persistence.EFCore.DbContext;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace MS.Microservice.Persistence.EFCore.Repository
{
    public class UserRepository : BasicRepositoryBase<User>, IUserRepository, IUserAccountIdLookup
    {
        private readonly ActivationDbContext _dbContext;

        public UserRepository([NotNull] ActivationDbContext dbContext) : base(dbContext)
        {
            _dbContext = dbContext;
        }

        public override async Task<bool> DeleteAsync([NotNull] Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);

            var users = await _dbContext.Users
                .Where(predicate)
                .ToListAsync(cancellationToken);
            foreach (var user in users)
            {
                user.Delete();
            }

            return users.Count != 0;
        }

        public override Task<bool> DeleteAsync([NotNull] User entity, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(entity);
            cancellationToken.ThrowIfCancellationRequested();

            entity.Delete();
            _dbContext.Users.Update(entity);
            return Task.FromResult(true);
        }

        public async Task<bool> RevokeSessionsAsync(int userId, CancellationToken cancellationToken = default)
            => await _dbContext.Users.Where(user => user.Id == userId && user.DeletedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.TokenVersion, user => user.TokenVersion + 1),
                    cancellationToken) == 1;

        public Task<bool> AnyAsync(Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
            => _dbContext.Users.AnyAsync(predicate, cancellationToken);

        public Task<List<RoleForAssignment>> GetRolesForAssignmentAsync(int[] roleIds, CancellationToken cancellationToken = default)
            => _dbContext.Roles
                .Where(role => roleIds.Contains(role.Id))
                .Select(role => new RoleForAssignment(role, role.Actions.Any(action =>
                    action.Path == LabPermissions.AssignRoles || action.Path == LabPermissions.ResetPassword)))
                .ToListAsync(cancellationToken);

        public Task<User?> FindForLoginAsync(string account, CancellationToken cancellationToken = default)
            => FindWithRolesAsync(account, cancellationToken);

        public Task<User?> FindWithRolesAsync(string account, CancellationToken cancellationToken = default)
            => _dbContext.Users.Include(user => user.Roles)
                .FirstOrDefaultAsync(user => user.Account == account && user.DeletedAt == null, cancellationToken);

        public override async Task<User?> FindAsync([NotNull] Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
        {
            return await _dbContext.Users
                .Include(u => u.Roles)
                    .ThenInclude(r => r.Actions)
                .Where(predicate)
                .FirstOrDefaultAsync(cancellationToken);
        }

        /// <summary>
        /// 供函数式领域服务使用，把数据库缺失结果安全地提升为 Option。
        /// </summary>
        public async Task<Option<User>> FindOptionAsync([NotNull] Expression<Func<User, bool>> predicate, CancellationToken cancellationToken = default)
            => await FindAsync(predicate, cancellationToken);

        public Task<Either<Error, User>> InsertEitherAsync([NotNull] User entity, CancellationToken cancellationToken = default)
            => EitherExtensions.TryAsync(() => InsertAsync(entity, cancellationToken), code: "user.insert");

        public Task<Result<User>> InsertResultAsync([NotNull] User entity, CancellationToken cancellationToken = default)
            => ResultExtensions.TryAsync(() => InsertAsync(entity, cancellationToken));

        public async Task<List<Role>> GetAllRoleAsync(CancellationToken cancellationToken = default)
        {
            return await _dbContext.Roles.AsNoTracking().ToListAsync(cancellationToken);
        }

        public ICollection<Role> ResolveExistingRoles(ICollection<Role> roles)
        {
            // Resolve before changing the navigation. DetectChanges could otherwise insert
            // detached catalog rows or track a second instance with the same key.
            var local = _dbContext.Roles.Local;
            var resolved = new List<Role>(roles.Count);
            foreach (var role in roles)
            {
                var existing = local.FindEntry(role.Id)?.Entity;
                if (existing is null)
                {
                    _dbContext.Entry(role).State = EntityState.Unchanged;
                }
                resolved.Add(existing ?? role);
            }
            return resolved;
        }

        public int? FindFzAccountId(string account)
            => _dbContext.Users.Where(user => user.FzAccount == account)
                .Select(user => (int?)user.Id).FirstOrDefault();

        public async Task<User?> GetAsync(int userId, CancellationToken cancellationToken = default)
        {
            return await FindAsync(p => p.Id == userId, cancellationToken);
        }

        public override async Task<User> InsertAsync([NotNull] User entity, CancellationToken cancellationToken = default)
        {
            // 直接调用仓储时可能传入未跟踪的角色。Web 写入已经查过这些角色，直接复用。
            if (entity.Roles.Any(role => _dbContext.Entry(role).State == EntityState.Detached))
            {
                var roleIds = entity.Roles.Select(role => role.Id).Distinct().ToArray();
                var roles = await _dbContext.Roles.Where(role => roleIds.Contains(role.Id)).ToListAsync(cancellationToken);
                if (roles.Count != roleIds.Length)
                {
                    throw new ArgumentException("存在未登记的角色。", nameof(entity));
                }

                entity.Roles.Clear();
                entity.AddRoles(roles);
            }

            var user = await _dbContext.Users.AddAsync(entity, cancellationToken);
            return user.Entity;
        }

        public override Task<User> UpdateAsync([NotNull] User entity, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(entity);
            cancellationToken.ThrowIfCancellationRequested();

            var entry = _dbContext.Entry(entity);
            if (entry.State == EntityState.Detached)
            {
                entry.State = EntityState.Modified;
            }
            return Task.FromResult(entity);
        }
    }
}
