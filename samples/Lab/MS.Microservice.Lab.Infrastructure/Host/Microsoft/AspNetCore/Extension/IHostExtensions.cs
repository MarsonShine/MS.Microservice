using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;

namespace Microsoft.AspNetCore.Hosting.Extension;

public static partial class IHostExtensions
{
    extension(IHost webHost)
    {
        [Obsolete("Apply schema changes with Lab.DatabaseMigrator. This adapter only invokes the supplied seed action.")]
        public IHost MigrateDbContext<TContext>(Action<TContext, IServiceProvider> seeder)
            where TContext : EntityFrameworkCore.DbContext
        {
            ArgumentNullException.ThrowIfNull(seeder);
            using var scope = webHost.Services.CreateScope();
            var services = scope.ServiceProvider;
            seeder(services.GetRequiredService<TContext>(), services);
            return webHost;
        }
    }
}
