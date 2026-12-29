using MS.Microservice.Lab.Application.Queries;
using Npgsql;

namespace MS.Microservice.Lab.Tests;

public sealed class LabUserQueryTests
{
    private const string ConnectionVariable = "LAB_RBAC_TEST_CONNECTION";

    [LabDatabaseFact]
    public async Task DefaultSearchPathSupportsSeededUsersWithAndWithoutRoles()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
        Assert.StartsWith("ms_lab_", connection.Database);
        connection.SearchPath = "public";
        var query = new UserQuery(connection.ConnectionString);

        var roles = await query.GetAllRoleAsync();
        var role = Assert.Single(roles, item => item.Name == "lab-message-operator");
        var reader = await query.GetPagedAsync("lab-reader");
        var operations = await query.GetPagedAsync("lab-operator");

        Assert.Equal(1, reader.TotalCount);
        Assert.Empty(Assert.Single(reader.Items).Role!);
        Assert.Equal([role.RoleId.ToString()], Assert.Single(operations.Items).Role!);
        Assert.Empty((await query.GetPagedAsync("lab-operator", 2, 1)).Items);
    }

    private sealed class LabDatabaseFactAttribute : FactAttribute
    {
        public LabDatabaseFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
            {
                Skip = "请将 LAB_RBAC_TEST_CONNECTION 指向已执行 --seed-lab-users 的独立 PostgreSQL 演练库。";
            }
        }
    }
}
