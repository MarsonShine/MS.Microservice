using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

internal abstract class BearerChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger logger,
    string defaultBaseAddress,
    bool useMaxTokens)
    : ChatCompletionsProviderBase(httpClientFactory, options, concurrency, timeProvider, logger), IAIChatProvider
{
    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteAsync(model, messages, request, CreateChatCompletions(model).CompleteAsync, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteStreamingAsync(model, messages, request, CreateChatCompletions(model).StreamAsync, cancellationToken);

    private OpenAIChatCompletions CreateChatCompletions(AIResolvedModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAIChatCompletions(GetBaseAddress(defaultBaseAddress),
            model.Model, new ApiKeyCredential(ProviderOptions.ApiKey!), useMaxTokens: useMaxTokens);
    }
}
