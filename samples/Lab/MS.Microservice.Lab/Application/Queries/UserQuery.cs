using Dapper;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Security;
using MS.Microservice.Core.Functional;
using MS.Microservice.Lab.Application.Models;
using MS.Microservice.Lab.Application.Queries.Constract;
using MS.Microservice.Lab.Infrastructure.Dapper;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MS.Microservice.Lab.Application.Queries
{
    public class UserQuery : IUserQuery
    {
        private readonly ConnectionString _connectionString;

        public UserQuery(ConnectionString connectionString)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public async Task<List<RoleResponse>> GetAllRoleAsync(CancellationToken cancellationToken = default)
        {
            var builder = new SqlBuilder();
            var selector = builder.AddTemplate("""
                select *
                from "Roles"
                /**where**/
                /**orderby**/
                """);
            var queryAsync = _connectionString.QueryAsync<dynamic>();
            var queryRoles = queryAsync(selector.RawSql);
            var queryRolesWithParameters = queryRoles((object?)selector.Parameters);
            var list = await queryRolesWithParameters(cancellationToken);

            var logs = list.Select(p => new RoleResponse
            {
                RoleId = p.Id,
                Name = p.Name,
                Description = p.Description,

            }).ToList();

            Func<int, int, int> multiply = (x, y) => x * y;
            Option<int> optX = F.Some(3),
                        optY = F.Some(4);

            var result3 = optX.Map(multiply).Match(
                () => F.None,
                (f) => optX.Match(
                    () => F.None,
                    (y) => F.Some(f(y))
                    )
                );

            var result4 =
                optX.Match(
                    none: () => F.None,
                    some: x => optY.Match(
                        none: () => F.None,
                        some: y => F.Some(multiply(x, y))));

            var result5 = optX.Map(multiply).Apply(optY);

            return logs.AsList();
        }

        public async Task<PagedResultDto<UserPagedResponse>> GetPagedAsync(string account, int pageIndex = 1, int pageSize = 10, CancellationToken cancellationToken = default)
        {
            var builder = new SqlBuilder();
            var selector = builder.AddTemplate("""
                select u."Account", u."IsDisabled", u."Telephone", u."CreatorId", u."UpdatorId",
                       u."Email", u."Name", u."FzAccount", u."FzId", r1."RoleIds"
                from "Users" as u
                left join (
                    select "UserId", string_agg("RoleId"::text, ',') as "RoleIds"
                    from "UserRoles"
                    group by "UserId"
                ) as r1 on u."Id" = r1."UserId"
                /**where**/
                /**orderby**/
                """);
            var counter = builder.AddTemplate("""
                select count(*)
                from "Users"
                /**where**/
                """);
            builder.WhereIf(account?.Length > 0, "\"Account\" = @account", new
            {
                account = account
            });
            var executeScalarAsync = _connectionString.ExecuteScalarAsync<long>();
            var countUsers = executeScalarAsync(counter.RawSql);
            var countUsersWithParameters = countUsers((object?)counter.Parameters);
            var totalCount = await countUsersWithParameters(cancellationToken);

            builder.OrderBy("\"Id\" asc limit @PageSize offset @Offset", new
            {
                Offset = (pageIndex - 1) * pageSize,
                PageSize = pageSize
            });
            var queryAsync = _connectionString.QueryAsync<dynamic>();
            var queryUsers = queryAsync(selector.RawSql);
            var queryUsersWithParameters = queryUsers((object?)selector.Parameters);
            var list = await queryUsersWithParameters(cancellationToken);

            var logs = list.Select(p => new UserPagedResponse
            {
                Account = p.Account,
                IsDisabled = p.IsDisabled,
                Telephone = SecretField.Phone(p.Telephone),
                CreatorId = p.CreatorId,
                UpdaterId = p.UpdatorId,
                Email = SecretField.HideEmailDetails(p.Email),
                Name = p.Name,
                FzAccount = p.FzAccount,
                FzId = p.FzId,
                Role = p.RoleIds.Split(","),
            }).ToList();

            return new PagedResultDto<UserPagedResponse>(totalCount: totalCount, logs.AsList());
        }
    }
}
