using Microsoft.EntityFrameworkCore;

namespace MS.Microservice.Lab.Application.Tools;

internal static class AuditDemo
{
    extension(IServiceCollection services)
    {
        internal IServiceCollection AddAuditDemo(IWebHostEnvironment environment, IConfiguration configuration)
        {
            var directory = Path.GetFullPath(Path.Combine(environment.ContentRootPath,
                ToolDemoDefaults.Value(configuration, "AuditStorageDirectory") ?? ".tools/audit-demo"));
            var webRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.WebRootPath
                ?? Path.Combine(environment.ContentRootPath, "wwwroot")));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (directory.Equals(webRoot, comparison) || directory.StartsWith(webRoot + Path.DirectorySeparatorChar, comparison))
            {
                throw new ToolDependencyException("ToolDemos:AuditStorageDirectory（必须位于 webroot 之外）");
            }

            services.AddDbContext<AuditDemoContext>(options => options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, "auditing.db"),
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()));
            return services;
        }
    }
}
