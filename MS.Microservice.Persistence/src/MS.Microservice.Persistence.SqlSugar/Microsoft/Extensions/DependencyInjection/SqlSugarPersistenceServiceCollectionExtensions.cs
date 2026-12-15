using Microsoft.Extensions.Logging;
using MS.Microservice.Persistence.SqlSugar;
using SqlSugar;

namespace Microsoft.Extensions.DependencyInjection;

public static class SqlSugarPersistenceServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddSqlSugarClient<TClient>(
            SqlSugarClientBuilderOptions options, Func<ConnectionConfig> connectionConfigFunc,
            Func<ConnectionConfig, TClient> clientBuilder) where TClient : class, ISqlSugarClient
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(connectionConfigFunc);
            ArgumentNullException.ThrowIfNull(clientBuilder);
            services.AddScoped<TClient>(provider =>
            {
                var configuration = connectionConfigFunc() ?? throw new InvalidOperationException("The connection factory returned null.");
                var client = clientBuilder(configuration) ?? throw new InvalidOperationException("The client factory returned null.");
                if (options.PrintLog && provider.GetService<ILogger<TClient>>() is { } logger)
                {
                    client.Aop.OnLogExecuting = (_, parameters) =>
                        logger.LogInformation("SqlSugar command with {ParameterCount} parameters", parameters?.Length ?? 0);
                }
                return client;
            });
            return services;
        }
    }
}
