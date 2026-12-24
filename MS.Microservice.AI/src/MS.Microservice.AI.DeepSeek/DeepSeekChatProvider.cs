using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.DeepSeek;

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
