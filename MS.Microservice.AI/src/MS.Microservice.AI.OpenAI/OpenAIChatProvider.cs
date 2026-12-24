using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

internal sealed class OpenAIChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<OpenAIChatProvider> logger)
    : ChatCompletionsProviderBase(httpClientFactory, options, concurrency, timeProvider, logger), IAIChatProvider
{
    public override string Name => OpenAIProviderDefaults.ProviderName;
    protected override string HttpClientName => OpenAIProviderDefaults.HttpClientName;

    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteAsync(model, messages, request, CreateChatCompletions(model).CompleteAsync, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteStreamingAsync(model, messages, request, CreateChatCompletions(model).StreamAsync, cancellationToken);

    private OpenAIChatCompletions CreateChatCompletions(AIResolvedModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAIChatCompletions(GetBaseAddress(OpenAIProviderDefaults.DefaultBaseAddress),
            model.Model, new ApiKeyCredential(ProviderOptions.ApiKey!));
    }
}
