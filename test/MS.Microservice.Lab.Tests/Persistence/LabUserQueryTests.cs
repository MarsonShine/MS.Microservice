using Dapper;
using Microsoft.AspNetCore.Identity;
using MS.Microservice.Lab.Application.Commands;
using MS.Microservice.Lab.Application.Demo;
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

    [LabDatabaseFact]
    public async Task DemoRegistrationAndPasswordChangesOnlyStoreVersionedHashes()
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
        Assert.StartsWith("ms_lab_", settings.Database);
        var schema = $"demo_{Guid.NewGuid():N}";
        settings.SearchPath = schema;
        settings.Pooling = false;
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync($"CREATE SCHEMA {schema}");
        try
        {
            await connection.ExecuteAsync("""
                CREATE TABLE users (account text PRIMARY KEY, password_hash text NOT NULL,
                    email text, phone_number text, created_at timestamptz)
                """);
            var input = new RegisterAccountCommand("demo", "TestPass123", "demo@example.org", "13800138000");
            var saved = await DemoSqlQueries.TrySaveRegisterAccount(settings.ConnectionString, DemoSqlQueries.InsertAccountSql, input);
            Assert.True(saved.IsRight && saved.Right);
            var hasher = new PasswordHasher<string>();
            const string readHash = "SELECT password_hash FROM users WHERE account = 'demo'";
            var original = await connection.QuerySingleAsync<string>(readHash);
            Assert.NotEqual(input.Password, original);
            Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(input.Account, original, input.Password));

            var update = new ChangePasswordCommand(input.Account, "Incorrect", "NewPass123");
            var denied = await DemoSqlQueries.TrySaveChangePassword(settings.ConnectionString, DemoSqlQueries.UpdatePasswordSql, update);
            Assert.True(denied.IsRight && !denied.Right);
            Assert.Equal(original, await connection.QuerySingleAsync<string>(readHash));
            var changed = await DemoSqlQueries.TrySaveChangePassword(settings.ConnectionString, DemoSqlQueries.UpdatePasswordSql,
                update with
                {
                    OldPassword = input.Password
                });
            Assert.True(changed.IsRight && changed.Right);
            var current = await connection.QuerySingleAsync<string>(readHash);
            Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(input.Account, current, update.NewPassword));
            Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(input.Account, current, input.Password));
        }
        finally
        {
            await connection.ExecuteAsync($"DROP TABLE IF EXISTS {schema}.users; DROP SCHEMA {schema}");
        }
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
