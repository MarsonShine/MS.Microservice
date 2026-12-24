using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.DeepSeek;

/// <summary>通过 OpenAI SDK 调用 DeepSeek 的聊天接口。生成中断的结束原因由 <c>OpenAIChatTransport</c> 在 SDK 解析前识别。</summary>
internal sealed class DeepSeekChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<DeepSeekChatProvider> logger)
    : BearerChatProvider(httpClientFactory, options, concurrency, timeProvider, logger,
        DeepSeekProviderDefaults.DefaultBaseAddress, useMaxTokens: true)
{
    public override string Name => DeepSeekProviderDefaults.ProviderName;
    protected override string HttpClientName => DeepSeekProviderDefaults.HttpClientName;
}
