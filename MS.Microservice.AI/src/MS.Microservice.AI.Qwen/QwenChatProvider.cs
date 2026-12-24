using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.Qwen;

/// <summary>通过百炼的 OpenAI 兼容接口发送聊天请求。聊天与 Qwen 媒体服务按供应商名称共享并发名额。</summary>
internal sealed class QwenChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<QwenChatProvider> logger)
    : BearerChatProvider(httpClientFactory, options, concurrency, timeProvider, logger,
        QwenProviderDefaults.DefaultBaseAddress, useMaxTokens: true)
{
    public override string Name => QwenProviderDefaults.ProviderName;
    protected override string HttpClientName => QwenProviderDefaults.HttpClientName;
}
