using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.Azure;

/// <summary>将图像生成和编辑请求发往 Azure 部署，两种接口都只接受 Base64 输出配置。</summary>
internal sealed class AzureImageProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger<AzureImageProvider> logger,
    AzureDeploymentRouter deployments)
    : OpenAICompatibleImageEditProviderBase(httpClientFactory, options, concurrency, timeProvider, logger)
{
    public override string Name => AzureOptions.ProviderName;
    protected override string HttpClientName => AzureOptions.HttpClientName;
    protected override string DefaultBaseAddress => throw new InvalidOperationException("Azure requires a configured deployment endpoint.");

    protected override (OpenAICompatibleRequestTarget Target, string? BodyModel, string ImagePartName) ResolveImageTarget(
        AIResolvedModel model, string relativePath)
    {
        var deployment = deployments.ResolveDeployment(model);
        // 部署接口把模型写在路径里，上传字段为 image。v1 接口在正文指定模型，上传字段为 image[]。
        if (deployment.Api is AzureDeploymentApi.Deployment)
        {
            return (deployment.CreateDeploymentRequestTarget(relativePath), null, "image");
        }

        var target = deployment.CreateRequestTarget($"{relativePath}?api-version=preview");
        return (target, target.Model, "image[]");
    }

    protected override string? GetImageResponseFormat(AIResolvedModel model)
    {
        if (model.ResponseFormat is not null && !string.Equals(model.ResponseFormat, "b64_json", StringComparison.OrdinalIgnoreCase))
        {
            throw new AIConfigurationException("Azure GPT Image supports only base64 output (b64_json).");
        }

        return null;
    }
}
