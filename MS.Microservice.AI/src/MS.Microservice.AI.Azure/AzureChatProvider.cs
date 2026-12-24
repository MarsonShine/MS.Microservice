using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.Azure;

internal sealed class AzureChatProvider(
    AzureDeploymentRouter deployments,
    AzureChatCompletionsAdapter chatCompletions,
    AzureResponsesChatAdapter responses) : IAIChatProvider
{
    public string Name => AzureOptions.ProviderName;

    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
    {
        var target = deployments.ResolveDeployment(model);
        return target.Deployment.Api is AzureDeploymentApi.Responses
            ? responses.GetResponseAsync(target.CreateRequestTarget("responses"), model, messages, request, cancellationToken)
            : chatCompletions.GetResponseAsync(model, messages, request, cancellationToken);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
    {
        var target = deployments.ResolveDeployment(model);
        return target.Deployment.Api is AzureDeploymentApi.Responses
            ? responses.GetStreamingResponseAsync(target.CreateRequestTarget("responses"), model, messages, request, cancellationToken)
            : chatCompletions.GetStreamingResponseAsync(model, messages, request, cancellationToken);
    }
}

internal sealed class AzureChatCompletionsAdapter(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<AzureChatCompletionsAdapter> logger,
    AzureDeploymentRouter deployments)
    : OpenAICompatibleChatProviderBase(httpClientFactory, options, concurrency, timeProvider, logger)
{
    public override string Name => AzureOptions.ProviderName;
    protected override string HttpClientName => AzureOptions.HttpClientName;
    protected override string DefaultBaseAddress => throw new InvalidOperationException("Azure requires a configured deployment endpoint.");

    protected override OpenAICompatibleRequestTarget ResolveTarget(AIResolvedModel model, string relativePath)
        => deployments.Resolve(model, relativePath);

    protected override void CustomizeRequest(OpenAICompatibleChatCompletionRequest payload, AIChatOptions request, AIResolvedModel model)
    {
        if (payload.MaxTokens is null || deployments.ResolveDeployment(model).Deployment.MaxTokenParameter == "max_tokens")
        {
            return;
        }

        payload.MaxCompletionTokens = payload.MaxTokens;
        payload.MaxTokens = null;
    }
}
