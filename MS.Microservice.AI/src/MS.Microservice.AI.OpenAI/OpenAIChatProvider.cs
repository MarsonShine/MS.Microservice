using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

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
