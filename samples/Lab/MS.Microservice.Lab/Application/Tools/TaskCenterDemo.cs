using Coravel;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Lab.Controller;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Search;
using MS.Microservice.Tasks;
using MS.Microservice.Tasks.Coravel;
using MS.Microservice.Tasks.Dashboard;
using MS.Microservice.Tasks.EFCore;

namespace MS.Microservice.Lab.Application.Tools;

internal sealed class LabTasksDbContext(DbContextOptions<LabTasksDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddTaskCenter();
}

internal static class TaskCenterDemo
{
    internal const string IndexQueue = "document-index";
    internal const string IndexHandler = "documents.index";
    internal const string SearchCatalogName = "documents.db";
    internal static string Scope(string owner) => "lab:" + DemoFileStore.OwnerTag(owner);

    internal static IServiceCollection AddTaskCenterDemo(this IServiceCollection services,
        IWebHostEnvironment environment, IConfiguration configuration)
    {
        var taskDirectory = PrivateDirectory(environment, configuration, "TaskCenterDirectory", ".tools/task-center");
        var indexDirectory = PrivateDirectory(environment, configuration, "SearchIndexDirectory", ".tools/document-search");
        Directory.CreateDirectory(taskDirectory);
        services.AddDbContext<LabTasksDbContext>(options => options.UseSqlite(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(taskDirectory, "tasks.db"), Pooling = false
            }.ToString()));
        services.AddEfCoreJobStore<LabTasksDbContext>();
        var csvDirectory = PrivateDirectory(environment, configuration, "DataTransferDirectory", ".tools/data-transfer");
        var csvDatabase = Path.Combine(csvDirectory, CsvTransfer.DatabaseName);
        services.AddDbContext<LabCsvDatabase>(options => options.UseSqlite(LabCsvDatabase.ConnectionString(csvDatabase)));
        services.AddSingleton(new CsvTransferFiles(Path.Combine(csvDirectory, "results"), csvDatabase));
        services.AddSingleton<CsvTransferCleanup>();
        services.AddHostedService(provider => provider.GetRequiredService<CsvTransferCleanup>());
        services.AddSingleton(_ => new DemoFileStore(environment, configuration));
        services.AddSingleton(_ => new DocumentSearchIndex(new() { DirectoryPath = indexDirectory }));
        if (configuration.GetValue<bool>("ToolDemos:SearchCatalogEnabled"))
        {
            var searchCatalog = Path.Combine(PrivateDirectory(environment, configuration, "SearchCatalogDirectory", ".tools/search-catalog"),
                SearchCatalogName);
            if (!File.Exists(searchCatalog))
            {
                throw new ToolDependencyException("ToolDemos:SearchCatalogDirectory（先运行 Lab.DatabaseMigrator --context search）");
            }

            services.AddSingleton(new LabSearchCatalog(searchCatalog));
            services.AddSingleton(provider => new LabSearchProjection(provider.GetRequiredService<LabSearchCatalog>(), indexDirectory));
            services.AddHostedService<LabSearchRecovery>();
        }

        // This sample owns a separate SQLite database. Production hosts apply their own EF migrations.
        services.AddHostedService<LabTasksDatabaseInitializer>();
        services.AddScheduler();
        services.AddTaskExecution(options =>
        {
            options.AddQueue(IndexQueue, 1);
            options.AddQueue(CsvTransfer.Queue, 1);
        })
            .AddJobHandler<DocumentIndexPayload, DocumentIndexJobHandler>(IndexHandler, 1, options =>
            {
                options.Queue = IndexQueue;
                options.SafeToRetry = true;
                options.Timeout = TimeSpan.FromMinutes(10);
            })
            .AddJobHandler<CsvImportPayload, CsvImportJob>(CsvTransfer.Import, 1, options => options.Queue = CsvTransfer.Queue)
            .AddJobHandler<CsvExportPayload, CsvExportJob>(CsvTransfer.Export, 1, options =>
            {
                options.Queue = CsvTransfer.Queue;
                options.SafeToRetry = true;
            });
        services.AddCoravelTaskCenter();
        services.AddTaskDashboard(options =>
        {
            options.Title = "Lab 任务中心";
            options.ResolveScope = context => context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is { } owner
                ? Scope(owner) : null;
            options.AllowAnonymousShell = true;
        });
        return services;
    }

    private static string PrivateDirectory(IWebHostEnvironment environment, IConfiguration configuration,
        string name, string defaultPath)
    {
        var directory = Path.GetFullPath(Path.Combine(environment.ContentRootPath,
            ToolDemoDefaults.Value(configuration, name) ?? defaultPath));
        var webRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.WebRootPath
            ?? Path.Combine(environment.ContentRootPath, "wwwroot")));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (directory.Equals(webRoot, comparison) || directory.StartsWith(webRoot + Path.DirectorySeparatorChar, comparison))
            throw new ToolDependencyException("ToolDemos:" + name + "（必须位于 webroot 之外）");
        return directory;
    }
}

internal sealed class LabTasksDatabaseInitializer(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LabTasksDbContext>().Database.EnsureCreatedAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
