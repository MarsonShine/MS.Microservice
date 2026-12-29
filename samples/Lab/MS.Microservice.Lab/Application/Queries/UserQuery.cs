using Dapper;
using MS.Microservice.Core.Dto;
using MS.Microservice.Core.Security;
using MS.Microservice.Lab.Application.Models;
using MS.Microservice.Lab.Application.Queries.Constract;
using MS.Microservice.Lab.Infrastructure.Dapper;
using MS.Microservice.Persistence.EFCore.DbContext;

namespace MS.Microservice.Lab.Application.Queries;

public class UserQuery(ConnectionString connectionString) : IUserQuery
{
    private const string Schema = ActivationDbContext.DEFAULT_SCHEMA;
    private readonly ConnectionString _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));

    public async Task<List<RoleResponse>> GetAllRoleAsync(CancellationToken cancellationToken = default)
    {
        const string sql = $"""
            SELECT "Id" AS "RoleId", "Name", "Description"
            FROM "{Schema}"."Roles"
            ORDER BY "Id"
            """;
        await using var connection = _connectionString.CreateConnection();
        var roles = await connection.QueryAsync<RoleResponse>(new CommandDefinition(sql, cancellationToken: cancellationToken));
        return roles.AsList();
    }

    public async Task<PagedResultDto<UserPagedResponse>> GetPagedAsync(
        string account, int pageIndex = 1, int pageSize = 10, CancellationToken cancellationToken = default)
    {
        const string filter = """u."DeletedAt" IS NULL AND (@Account = '' OR u."Account" = @Account)""";
        const string sql = $"""
            SELECT count(*) FROM "{Schema}"."Users" u WHERE {filter};

            SELECT u."Account", u."IsDisabled", u."Telephone", u."CreatorId", u."UpdatorId" AS "UpdaterId",
                   u."Email", u."Name", u."FzAccount", u."FzId",
                   ARRAY(SELECT ur."RoleId"::text FROM "{Schema}"."UserRoles" ur
                         WHERE ur."UserId" = u."Id" ORDER BY ur."RoleId") AS "Role"
            FROM "{Schema}"."Users" u
            WHERE {filter}
            ORDER BY u."Id" LIMIT @PageSize OFFSET @Offset
            """;

        var parameters = new
        {
            Account = account ?? "",
            PageSize = pageSize,
            Offset = ((long)pageIndex - 1) * pageSize
        };
        await using var connection = _connectionString.CreateConnection();
        await using var results = await connection.QueryMultipleAsync(
            new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
        var count = await results.ReadSingleAsync<long>();
        var users = (await results.ReadAsync<UserPagedResponse>()).AsList();
        foreach (var user in users)
        {
            if (user.Telephone is not null)
            {
                user.Telephone = SecretField.Phone(user.Telephone);
            }
            user.Email = SecretField.HideEmailDetails(user.Email ?? "");
        }

        return new PagedResultDto<UserPagedResponse>(count, users);
    }
}
