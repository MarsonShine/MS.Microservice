using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.Qwen;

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
