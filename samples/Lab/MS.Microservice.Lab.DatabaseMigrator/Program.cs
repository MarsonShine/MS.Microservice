using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MS.Microservice.Core.Auditing;
using MS.Microservice.Lab.Application.Tools;
using MS.Microservice.Domain;
using MS.Microservice.Domain.Events;
using MS.Microservice.Infrastructure.EventSourcing;
using MS.Microservice.Lab.Persistence;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Persistence.EFCore.DbContext;

var builder = Host.CreateApplicationBuilder(args);
var target = GetRequiredContext(args);
var seed = args.Contains("--seed-lab-users", StringComparer.Ordinal);
var seedAdmin = args.Contains("--seed-lab-admin", StringComparer.Ordinal);
var normalize = args.Contains("--normalize-lab-permissions", StringComparer.Ordinal);
if ((seed || seedAdmin || normalize) && target is not ("activation" or "all"))
{
    throw new ArgumentException("Lab identity operations require the activation target.");
}
if (seed || seedAdmin)
{
    var database = new Npgsql.NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("ActivationConnection")).Database;
    if (database?.StartsWith("ms_lab_", StringComparison.Ordinal) != true)
    {
        throw new ArgumentException("Lab user seeding is restricted to explicitly named ms_lab_ databases.");
    }
}

if (target is "activation" or "all")
{
    await MigrateActivationAsync(builder.Configuration, seed, seedAdmin, normalize);
}

if (target is "eventstore" or "all")
{
    await MigrateEventStoreAsync(builder.Configuration);
}

if (target == "tool-demos")
{
    await MigrateToolDemosAsync(builder.Configuration);
}

if (target == "data-transfer")
{
    await LabCsvDatabase.InitializeAsync(AbsolutePath(builder.Configuration, "database"));
}

if (target == "tenant-notes")
{
    await TenantNotes.MigrateAsync(AbsolutePath(builder.Configuration, "database"));
}

if (target == "search")
{
    await LabSearchCatalog.InitializeAsync(AbsolutePath(builder.Configuration, "database"));
}

if (target is "search-rebuild" or "search-rollback")
{
    var catalog = new LabSearchCatalog(AbsolutePath(builder.Configuration, "database"));
    var generation = await LabSearchProjection.RebuildAsync(catalog, AbsolutePath(builder.Configuration, "index-directory"),
        rollback: target == "search-rollback");
    Console.WriteLine($"Active Lab search generation: {generation}");
}

static string GetRequiredContext(string[] args)
{
    var contextIndex = Array.FindIndex(
        args,
        argument => string.Equals(argument, "--context", StringComparison.OrdinalIgnoreCase));
    if (contextIndex < 0 || contextIndex == args.Length - 1)
    {
        throw new ArgumentException(
            "Use --context activation, eventstore, tool-demos, data-transfer, tenant-notes, search, search-rebuild, search-rollback, or all.");
    }

    var target = args[contextIndex + 1].ToLowerInvariant();
    return target is "activation" or "eventstore" or "tool-demos" or "data-transfer" or "tenant-notes" or "search" or "search-rebuild" or "search-rollback" or "all"
        ? target
        : throw new ArgumentException(
            $"Unsupported migration target '{target}'. Use activation, eventstore, tool-demos, data-transfer, tenant-notes, search, search-rebuild, search-rollback, or all.");
}

static string AbsolutePath(IConfiguration configuration, string option)
{
    var path = configuration[option];
    return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        ? path
        : throw new ArgumentException($"Use --{option} with an absolute path.");
}

static async Task MigrateActivationAsync(IConfiguration configuration, bool seed, bool seedAdmin, bool normalize)
{
    var connectionString = GetRequiredConnectionString(configuration, "ActivationConnection");
    var options = new DbContextOptionsBuilder<ActivationDbContext>()
        .UseNpgsql(connectionString, npgsql =>
            npgsql.MigrationsHistoryTable("__MigrationsHistory", ActivationDbContext.DEFAULT_SCHEMA))
        .Options;
    var settings = configuration
        .GetSection(MsPlatformDbContextSettings.SectionName)
        .Get<MsPlatformDbContextSettings>() ?? new MsPlatformDbContextSettings();

    await using var context = new ActivationDbContext(
        options,
        Options.Create(settings),
        new NoOpDomainEventDispatcher());
    await context.Database.MigrateAsync();
    if (normalize)
    {
        var count = await LabPermissionMigration.NormalizeAsync(context);
        Console.WriteLine($"Updated {count} Lab permission paths.");
    }
    if (seedAdmin)
    {
        await LabIdentitySeed.SeedAdminAsync(context, configuration["LabBootstrap:AdminPassword"] ?? "");
    }
    if (seed)
    {
        await LabIdentitySeed.SeedAsync(context,
                configuration["LabBootstrap:OperatorPassword"] ?? "",
                configuration["LabBootstrap:ReaderPassword"] ?? "");
    }
}

static async Task MigrateEventStoreAsync(IConfiguration configuration)
{
    var connectionString = GetRequiredConnectionString(configuration, "EventStoreConnection");
    var options = new DbContextOptionsBuilder<EventStoreDbContext>()
        .UseNpgsql(connectionString, npgsql =>
            npgsql.MigrationsHistoryTable("__MigrationsHistory", EventStoreDbContext.DefaultSchema))
        .Options;

    await using var context = new EventStoreDbContext(options);
    await context.Database.MigrateAsync();
}

static string GetRequiredConnectionString(IConfiguration configuration, string name)
{
    var connectionString = configuration.GetConnectionString(name);
    return !string.IsNullOrWhiteSpace(connectionString)
        ? connectionString
        : throw new InvalidOperationException($"ConnectionStrings:{name} is required.");
}

static async Task MigrateToolDemosAsync(IConfiguration configuration)
{
    var root = AbsolutePath(configuration, "lab-root");
    var web = Path.GetFullPath(Path.Combine(root, configuration["webroot"] ?? "wwwroot"));
    string Database(string? setting, string fallback, string file)
    {
        var configured = setting is null ? null : configuration["ToolDemos:" + setting]?.Trim();
        var directory = Path.GetFullPath(Path.Combine(root, string.IsNullOrEmpty(configured) ? fallback : configured));
        var relative = Path.GetRelativePath(web, directory);
        if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("Tool databases must be outside the web root.");
        }
        Directory.CreateDirectory(directory);
        return new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, file),
            Pooling = false
        }.ToString();
    }

    await using var audit = new AuditDemoContext(new DbContextOptionsBuilder<AuditDemoContext>()
        .UseSqlite(Database("AuditStorageDirectory", ".tools/audit-demo", "auditing.db")).Options, new AuditOperationContext());
    await using var sensitive = new SensitiveDemoContext(new DbContextOptionsBuilder<SensitiveDemoContext>()
        .UseSqlite(Database(null, ".tools/sensitive-data", "records.db")).Options, new AuditOperationContext());
    await using var tasks = new LabTasksDbContext(new DbContextOptionsBuilder<LabTasksDbContext>()
        .UseSqlite(Database("TaskCenterDirectory", ".tools/task-center", "tasks.db")).Options);
    await audit.Database.EnsureCreatedAsync();
    await sensitive.Database.EnsureCreatedAsync();
    await tasks.Database.EnsureCreatedAsync();
}
