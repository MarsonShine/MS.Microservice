using Microsoft.EntityFrameworkCore;

namespace MS.Microservice.Lab.Application.Tools;

internal static class SensitiveDataDemo
{
    extension(IServiceCollection services)
    {
        internal IServiceCollection AddSensitiveDataDemo(IWebHostEnvironment environment)
        {
            var directory = Path.GetFullPath(Path.Combine(environment.ContentRootPath, ".tools", "sensitive-data"));
            var webRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot")));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (directory.Equals(webRoot, comparison) || directory.StartsWith(webRoot + Path.DirectorySeparatorChar, comparison))
            {
                throw new InvalidOperationException("Sensitive data demo storage must be outside webroot.");
            }

            services.AddDbContext<SensitiveDemoContext>(options => options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory, "records.db"),
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString()));
            return services;
        }
    }
}
