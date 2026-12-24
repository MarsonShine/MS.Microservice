using MS.Microservice.AI.AgentHarness.PostgreSql;
using Npgsql;

if (args is not (["migrate"] or ["purge-expired"]))
{
    Console.Error.WriteLine("请选择 migrate 或 purge-expired。");
    return 2;
}

var connection = Environment.GetEnvironmentVariable("AGENT_HARNESS_POSTGRES");
if (string.IsNullOrWhiteSpace(connection))
{
    Console.Error.WriteLine("请先设置 AGENT_HARNESS_POSTGRES，指向目标 PostgreSQL 数据库。");
    return 2;
}

await using var source = NpgsqlDataSource.Create(connection);
var migrator = new AgentDatabaseMigrator(source);
if (args[0] == "migrate")
{
    await migrator.MigrateAsync();
    Console.WriteLine("Agent Harness 数据表已就绪。");
}
else
{
    var count = await migrator.PurgeExpiredAsync();
    Console.WriteLine($"已清理 {count} 份过期快照。");
}

return 0;
