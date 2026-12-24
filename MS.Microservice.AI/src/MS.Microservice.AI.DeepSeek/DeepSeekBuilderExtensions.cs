using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.DeepSeek;

namespace Microsoft.Extensions.DependencyInjection;

public static class DeepSeekBuilderExtensions
{
    extension(AIBuilder builder)
    {
        /// <summary>注册 DeepSeek 聊天服务。默认 HTTP 处理器不跟随重定向，宿主应配置最终服务地址。</summary>
        public AIBuilder AddDeepSeek()
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.AddProviderHttpClient(DeepSeekProviderDefaults.HttpClientName);
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAIChatProvider, DeepSeekChatProvider>());
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AIOptions>, DeepSeekOptionsValidator>());
            return builder;
        }
    }
}
