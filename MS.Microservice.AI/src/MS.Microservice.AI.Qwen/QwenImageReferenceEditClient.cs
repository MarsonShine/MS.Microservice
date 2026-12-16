using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.Qwen;

/// <summary>
/// Routing client for Qwen reference-image editing. Resolves the model via
/// <see cref="IAIModelResolver"/> and delegates to <see cref="QwenImageEditProvider"/>.
/// </summary>
public sealed class QwenImageReferenceEditClient(
    IAIModelResolver modelResolver,
    IEnumerable<IAIImageEditProvider> providers,
    IOptions<AIPayloadLimitOptions>? payloadLimits = null) : IQwenImageReferenceEditClient
{
    private readonly QwenImageEditProvider provider = providers.OfType<QwenImageEditProvider>().SingleOrDefault()
        ?? throw new AIConfigurationException("Qwen image editing requires the Qwen provider.");
    private readonly AIProductionPipeline? pipeline;

    public QwenImageReferenceEditClient(IAIModelResolver modelResolver, IEnumerable<IAIImageEditProvider> providers,
        IOptions<AIPayloadLimitOptions> payloadLimits, AIProductionPipeline pipeline)
        : this(modelResolver, providers, payloadLimits)
    {
        this.pipeline = pipeline;
    }

    public async ValueTask<AIImageResponse> EditReferenceAsync(
        QwenImageReferenceEditRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.ReferenceImageUrl))
        {
            throw new AIConfigurationException("Qwen image reference edit request must include a ReferenceImageUrl.");
        }

        // The resolver takes a binary edit request but only reads routing fields.
        var routing = new AIImageEditRequest
        {
            Prompt = request.Prompt,
            Image = new AIBinaryContent { Content = [] },
            Provider = request.Model is null ? null : QwenProviderDefaults.ProviderName,
            Model = request.Model,
            Scenario = request.Scenario,
            RequestId = request.RequestId,
            Count = request.Count,
            Size = request.Size,
            Timeout = request.Timeout,
        };
        AIRequestValidator.ValidateImageEditFields(routing, payloadLimits?.Value);
        var resolvedModel = modelResolver.ResolveImageEditModel(routing);
        if (!string.Equals(resolvedModel.Provider, provider.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new AIConfigurationException("Reference-image editing requires a Qwen image edit model.");
        }

        if (pipeline is null)
        {
            return await provider.EditReferenceAsync(resolvedModel, request, cancellationToken).ConfigureAwait(false);
        }

        var context = new AIRequestContext
        {
            Provider = resolvedModel.Provider,
            Model = resolvedModel.Model,
            Capability = AICapability.ImageEdit,
            Scenario = resolvedModel.Scenario,
            RequestId = request.RequestId
        };
        return await pipeline.ExecuteAsync(context, token => provider.EditReferenceAsync(resolvedModel, request, token),
            response => response.Usage, cancellationToken).ConfigureAwait(false);
    }
}
