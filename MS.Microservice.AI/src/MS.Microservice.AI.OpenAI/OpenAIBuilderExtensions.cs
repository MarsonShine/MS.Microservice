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

            builder.AddProviderHttpClient(OpenAIProviderDefaults.HttpClientName);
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
