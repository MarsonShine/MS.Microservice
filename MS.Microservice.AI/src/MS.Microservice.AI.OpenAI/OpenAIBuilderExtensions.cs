using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace Microsoft.Extensions.DependencyInjection;

public static class OpenAIBuilderExtensions
{
    extension(AIBuilder builder)
    {
        /// <summary>注册 OpenAI 的聊天和媒体服务。默认 HTTP 处理器不跟随重定向，宿主应配置最终服务地址。</summary>
        public AIBuilder AddOpenAI()
        {
            ArgumentNullException.ThrowIfNull(builder);

            // Chat 和媒体都按解析后的模型逐次计时，避免 HttpClient 默认的 100 秒截断更长的请求。
            // 307 和 308 可能重发正文，绕过 Agent 的请求次数限制。
            builder.Services.AddHttpClient(OpenAIProviderDefaults.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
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
                });
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIChatProvider, OpenAIChatProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAITtsProvider, OpenAITtsProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIAsrProvider, OpenAIAsrProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIImageGenerationProvider, OpenAIImageGenerationProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIImageEditProvider, OpenAIImageEditProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AIOptions>, OpenAIOptionsValidator>());
            return builder;
        }
    }
}
