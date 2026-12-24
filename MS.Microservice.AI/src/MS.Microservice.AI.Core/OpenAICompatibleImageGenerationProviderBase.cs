using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

/// <summary>发送图像生成请求并解析图像地址或 Base64 数据。所有条目都缺少可用图像时，整次调用失败。</summary>
internal abstract class OpenAICompatibleImageGenerationProviderBase : OpenAICompatibleMediaProviderBase, IAIImageGenerationProvider
{
    protected OpenAICompatibleImageGenerationProviderBase(
        IHttpClientFactory httpClientFactory,
        IOptions<AIOptions> options,
        AIProviderConcurrency concurrency,
        TimeProvider timeProvider,
        ILogger logger)
        : base(httpClientFactory, options, concurrency, timeProvider, logger)
    {
    }

    public ValueTask<AIImageResponse> GenerateAsync(AIResolvedModel model, AIImageGenerationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(request);

        return new ValueTask<AIImageResponse>(ExecuteAsync(
            AICapability.ImageGeneration,
            "image_generation",
            model,
            request.RequestId,
            () => CreateImageGenerationRequest(model, request),
            (httpResponse, requestCancellationToken) => ParseImageResponseAsync(httpResponse, AICapability.ImageGeneration, model, request.RequestId, requestCancellationToken),
            cancellationToken));
    }

    protected virtual string RelativeImageGenerationPath => "images/generations";

    protected virtual string? GetImageResponseFormat(AIResolvedModel model) => model.ResponseFormat ?? "b64_json";

    /// <summary>选择请求目标、正文中的模型名和编辑接口的图片字段名。部署已由路径指定时，正文模型名可以为空。</summary>
    protected virtual (OpenAICompatibleRequestTarget Target, string? BodyModel, string ImagePartName) ResolveImageTarget(
        AIResolvedModel model, string relativePath)
    {
        var target = ResolveTarget(model, relativePath);
        return (target, target.Model, "image");
    }

    private HttpRequestMessage CreateImageGenerationRequest(AIResolvedModel model, AIImageGenerationRequest request)
    {
        var (target, bodyModel, _) = ResolveImageTarget(model, RelativeImageGenerationPath);
        return CreateJsonRequest(target, new
        {
            model = bodyModel,
            prompt = request.Prompt,
            n = model.Count ?? 1,
            size = model.Size,
            quality = model.Quality,
            response_format = GetImageResponseFormat(model),
        });
    }

    protected Task<AIImageResponse> ParseImageResponseAsync(
        HttpResponseMessage httpResponse,
        AICapability capability,
        AIResolvedModel model,
        string? requestId,
        CancellationToken cancellationToken)
    {
        return ParseImageCoreResponseAsync(httpResponse, capability, model, requestId, cancellationToken);
    }

    protected async Task<AIImageResponse> ParseImageCoreResponseAsync(
        HttpResponseMessage httpResponse,
        AICapability capability,
        AIResolvedModel model,
        string? requestId,
        CancellationToken cancellationToken)
    {
        if (!httpResponse.IsSuccessStatusCode)
        {
            throw await CreateProviderExceptionAsync(httpResponse, capability, model, requestId, cancellationToken).ConfigureAwait(false);
        }

        await using var responseStream = await httpResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;

        if (!root.TryGetProperty("data", out var dataElement) || dataElement.ValueKind != JsonValueKind.Array)
        {
            throw new AIProviderException(
                $"AI provider '{Name}' returned an invalid image response.",
                AIErrorCodes.ResponseInvalid,
                capability,
                provider: Name,
                model: model.Model,
                scenario: model.Scenario,
                requestId: requestId,
                providerRequestId: GetProviderRequestId(httpResponse));
        }

        var images = new List<AIImageData>();
        foreach (var item in dataElement.EnumerateArray())
        {
            var url = TryGetString(item, "url");
            var revisedPrompt = TryGetString(item, "revised_prompt");
            AIBinaryContent? content = null;
            var base64 = TryGetString(item, "b64_json");

            if (!string.IsNullOrWhiteSpace(base64))
            {
                content = new AIBinaryContent
                {
                    Content = Convert.FromBase64String(base64),
                    ContentType = "image/png",
                    FileName = "image.png",
                };
            }

            if (url is null && content is null)
            {
                continue;
            }

            images.Add(new AIImageData
            {
                Url = url,
                Content = content,
                RevisedPrompt = revisedPrompt,
            });
        }

        if (images.Count == 0)
        {
            throw new AIProviderException(
                $"AI provider '{Name}' returned an empty image result.",
                AIErrorCodes.ResponseInvalid,
                capability,
                provider: Name,
                model: model.Model,
                scenario: model.Scenario,
                requestId: requestId,
                providerRequestId: GetProviderRequestId(httpResponse));
        }

        return new AIImageResponse
        {
            Provider = Name,
            Model = model.Model,
            Images = images,
            Usage = MapUsage(root),
            ProviderRequestId = GetProviderRequestId(httpResponse),
        };
    }
}
