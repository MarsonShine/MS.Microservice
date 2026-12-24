using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MS.Microservice.AI.Core;

/// <summary>
/// Fluent builder returned by <c>AddMicroserviceAI(...)</c>.
/// Call provider-specific extension methods such as <c>.AddOpenAI()</c>,
/// <c>.AddDeepSeek()</c>, or <c>.AddQwen()</c> to register concrete providers.
/// </summary>
public sealed class AIBuilder
{
    /// <summary>
    /// Initializes a new instance of <see cref="AIBuilder"/>.
    /// </summary>
    /// <param name="services">The application service collection.</param>
    public AIBuilder(IServiceCollection services)
    {
        Services = services;
    }

    internal AIBuilder(IServiceCollection services, IConfigurationSection section) : this(services)
    {
        Section = section;
    }

    internal IConfigurationSection? Section
    {
        get;
    }

    /// <summary>The application service collection for further registration.</summary>
    public IServiceCollection Services
    {
        get;
    }

    internal void AddProviderHttpClient(string name)
    {
        // 由模型控制每次尝试的时限。自动跟随 307 或 308 可能重发正文，绕过 Agent 的请求次数限制。
        Services.AddHttpClient(name, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler((handler, _) =>
            {
                if (handler is SocketsHttpHandler sockets)
                {
                    sockets.AllowAutoRedirect = false;
                }
                else if (handler is HttpClientHandler client)
                {
                    client.AllowAutoRedirect = false;
                }
            })
            .RedactLoggedHeaders(static _ => true);
    }
}
