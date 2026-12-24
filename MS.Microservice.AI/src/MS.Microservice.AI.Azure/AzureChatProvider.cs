using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.Azure;

internal sealed class AzureChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<AzureChatProvider> logger,
    AzureDeploymentRouter deployments)
    : ChatCompletionsProviderBase(httpClientFactory, options, concurrency, timeProvider, logger), IAIChatProvider
{
    public override string Name => AzureOptions.ProviderName;
    protected override string HttpClientName => AzureOptions.HttpClientName;

    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
    {
        var target = deployments.ResolveDeployment(model);
        return ExecuteAsync(model, messages, request, target.Api is AzureDeploymentApi.Responses
            ? new AzureResponses(target).CompleteAsync
            : CreateChatCompletions(target).CompleteAsync, cancellationToken);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
    {
        var target = deployments.ResolveDeployment(model);
        return ExecuteStreamingAsync(model, messages, request, target.Api is AzureDeploymentApi.Responses
            ? new AzureResponses(target).StreamAsync
            : CreateChatCompletions(target).StreamAsync, cancellationToken);
    }

    private static OpenAIChatCompletions CreateChatCompletions(AzureDeploymentTarget target)
        => new(target.ApiBase, target.Deployment.Deployment!, new ApiKeyCredential(target.Resource.ApiKey!),
            apiKeyHeader: "api-key", useMaxTokens: target.Deployment.MaxTokenParameter == "max_tokens");
}
