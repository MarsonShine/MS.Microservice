using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.Qwen;

namespace Microsoft.Extensions.DependencyInjection;

public static class QwenBuilderExtensions
{
    extension(AIBuilder builder)
    {
        /// <summary>注册 Qwen 的聊天和媒体服务。默认 HTTP 处理器不跟随重定向，宿主应配置最终服务地址。</summary>
        public AIBuilder AddQwen()
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.AddProviderHttpClient(QwenProviderDefaults.HttpClientName);
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIChatProvider, QwenChatProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAITtsProvider, QwenTtsProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIAsrProvider, QwenAsrProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIImageGenerationProvider, QwenImageGenerationProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIImageEditProvider, QwenImageEditProvider>());
            builder.Services.TryAddSingleton<IQwenImageReferenceEditClient, QwenImageReferenceEditClient>();
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AIOptions>, QwenOptionsValidator>());
            return builder;
        }
    }
}
