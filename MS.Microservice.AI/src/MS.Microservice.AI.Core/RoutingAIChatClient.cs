using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

/// <summary>按模型和场景选择供应商，并在每次聊天调用外层执行一次治理管线。</summary>
public sealed class RoutingAIChatClient(
    IAIModelResolver modelResolver,
    IAIProviderFactory providerFactory,
    IOptions<AIPayloadLimitOptions>? payloadLimits = null,
    AIProductionPipeline? pipeline = null) : IChatClient
{
    /// <inheritdoc/>
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var (input, request, model, provider) = Resolve(messages, options, false);
        return pipeline is null
            ? await provider.GetResponseAsync(model, input, request, cancellationToken).ConfigureAwait(false)
            : await pipeline.ExecuteAsync(
                CreateContext(model, request),
                token => provider.GetResponseAsync(model, input, request, token),
                response => ForAccounting(response.Usage) ?? AIUsage.Zero,
                cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (input, request, model, provider) = Resolve(messages, options, true);
        return pipeline is null
            ? provider.GetStreamingResponseAsync(model, input, request, cancellationToken)
            : pipeline.ExecuteStreamAsync(
                CreateContext(model, request),
                token => provider.GetStreamingResponseAsync(model, input, request, token),
                update => ForAccounting(update.Contents.OfType<UsageContent>().LastOrDefault()?.Details),
                cancellationToken);
    }

    /// <inheritdoc/>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <summary>路由器不持有独占资源，供应商和治理服务的生命周期由宿主管理。</summary>
    public void Dispose()
    {
    }

    private (ChatMessage[], AIChatOptions, AIResolvedModel, IAIChatProvider) Resolve(
        IEnumerable<ChatMessage> messages, ChatOptions? options, bool streaming)
    {
        var (input, request) = AIRequestValidator.ValidateChatRequest(messages, options, payloadLimits?.Value, streaming);
        var model = modelResolver.ResolveChatModel(request);
        return (input, request, model, providerFactory.GetRequiredChatProvider(model.Provider));
    }

    private static AIUsage? ForAccounting(UsageDetails? usage) => usage is null ? null : new AIUsage
    {
        InputTokens = checked((int)(usage.InputTokenCount ?? 0)),
        OutputTokens = checked((int)(usage.OutputTokenCount ?? 0)),
        TotalTokens = checked((int)(usage.TotalTokenCount ?? 0))
    };

    private static AIRequestContext CreateContext(AIResolvedModel model, AIChatOptions request) => new()
    {
        Provider = model.Provider,
        Model = model.Model,
        Capability = AICapability.Chat,
        Scenario = model.Scenario,
        RequestId = request.RequestId,
    };
}
