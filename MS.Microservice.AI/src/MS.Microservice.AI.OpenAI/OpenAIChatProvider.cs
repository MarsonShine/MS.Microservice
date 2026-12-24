using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

/// <summary>使用 OpenAI 的 Chat Completions 协议。配置自定义端点时，该端点也须支持 <c>max_completion_tokens</c>。</summary>
internal sealed class OpenAIChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<OpenAIChatProvider> logger)
    : BearerChatProvider(httpClientFactory, options, concurrency, timeProvider, logger,
        OpenAIProviderDefaults.DefaultBaseAddress, useMaxTokens: false)
{
    public override string Name => OpenAIProviderDefaults.ProviderName;
    protected override string HttpClientName => OpenAIProviderDefaults.HttpClientName;
}
