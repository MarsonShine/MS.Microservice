using Microsoft.Extensions.Logging;
using NSubstitute;
using SqlSugar;

namespace MS.Microservice.Persistence.SqlSugar.Tests;

public sealed class ScopedClientTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    public void ClientIsCreatedOncePerScopeAndNeverAtRegistration(int scopeCount)
    {
        var created = 0;
        var services = new ServiceCollection();
        services.AddSqlSugarClient<SqlSugarClient>(new(), () => new()
        {
            ConnectionString = "Data Source=:memory:",
            DbType = DbType.Sqlite,
            IsAutoCloseConnection = true
        }, configuration => { created++; return new SqlSugarClient(configuration); });
        Assert.Equal(0, created);
        using var provider = services.BuildServiceProvider();
        var clients = new List<SqlSugarClient>();
        for (var index = 0; index < scopeCount; index++)
        {
            using var scope = provider.CreateScope();
            var client = scope.ServiceProvider.GetRequiredService<SqlSugarClient>();
            Assert.Same(client, scope.ServiceProvider.GetRequiredService<SqlSugarClient>());
            Assert.DoesNotContain(clients, previous => ReferenceEquals(previous, client));
            clients.Add(client);
        }
        Assert.Equal(scopeCount, created);
    }

    [Fact]
    public void PrintLogReportsOnlyParameterCountToHostLogger()
    {
        var logger = Substitute.For<ILogger<SqlSugarClient>>();
        var services = new ServiceCollection();
        services.AddSingleton(logger);
        services.AddSqlSugarClient<SqlSugarClient>(new()
        {
            PrintLog = true
        }, () => new()
        {
            ConnectionString = "Data Source=:memory:",
            DbType = DbType.Sqlite
        }, configuration => new SqlSugarClient(configuration));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<SqlSugarClient>();

        client.CurrentConnectionConfig.AopEvents.OnLogExecuting("private SQL", [new SugarParameter("name", "private value")]);

        var entry = Assert.Single(logger.ReceivedCalls(), call => call.GetMethodInfo().Name == nameof(ILogger.Log));
        var arguments = entry.GetArguments();
        Assert.Equal(LogLevel.Information, arguments[0]);
        Assert.Contains("1", arguments[2]!.ToString());
        Assert.DoesNotContain("private", arguments[2]!.ToString());
    }

    [Fact]
    public void MissingFactoriesFailAtRegistration()
    {
        var services = new ServiceCollection();
        Assert.Throws<ArgumentNullException>(() => services.AddSqlSugarClient<SqlSugarClient>(new(), null!, config => new(config)));
        Assert.Throws<ArgumentNullException>(() => services.AddSqlSugarClient<SqlSugarClient>(new(), () => new(), null!));
    }

    [Fact]
    public void GenericAssemblyDoesNotCarryUserDemo()
        => Assert.DoesNotContain(typeof(SqlSugarOptions).Assembly.GetTypes(), type => type.Name.Contains("UserDemo"));
}
