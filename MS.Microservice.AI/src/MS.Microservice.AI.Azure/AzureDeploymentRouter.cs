using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.Azure;

/// <summary>按能力和模型别名查找已启用的 Azure 部署及其所属资源。</summary>
internal sealed class AzureDeploymentRouter(IOptions<AzureOptions> azure, IOptions<AIOptions> ai)
{
    public OpenAICompatibleRequestTarget Resolve(AIResolvedModel model, string relativePath)
        => ResolveDeployment(model).CreateRequestTarget(relativePath);

    public AzureDeploymentTarget ResolveDeployment(AIResolvedModel model)
    {
        if (!AIOptionsLookup.TryGetProvider(ai.Value, AzureOptions.ProviderName, out var provider) || !provider.Enabled)
        {
            throw new AIConfigurationException("The Azure AI provider is disabled or missing from configuration.");
        }

        return Select(azure.Value, model.Capability, model.Model)
            ?? throw new AIConfigurationException($"No enabled Azure deployment is configured for {model.Capability} model '{model.Model}'.");
    }

    internal static AzureDeploymentTarget? Select(
        AzureOptions options, AICapability capability, string model)
    {
        (AzureCloudModelOptions? Group, AzureDeploymentApi? DefaultApi) cloud = capability switch
        {
            AICapability.Chat => (options.Cloud.Chat, null),
            AICapability.ImageGeneration or AICapability.ImageEdit => (options.Cloud.Image, AzureDeploymentApi.Deployment),
            _ => (null, null),
        };

        // 配置了对应的 AzureCloud 分组后，该能力只查此分组。别名缺失或资源禁用时不能转发到其他资源。
        if (cloud.Group is { } group)
        {
            return group.Models.TryGetValue(model, out var deployment) && deployment.Enabled && deployment.Resource is not null
                && group.Resources.TryGetValue(deployment.Resource, out var resource) && resource.Enabled
                ? new AzureDeploymentTarget(deployment, resource, cloud.DefaultApi)
                : null;
        }

        if (!options.Deployments.TryGetValue(capability, out var aliases))
        {
            return null;
        }

        foreach (var (alias, candidates) in aliases)
        {
            if (!string.Equals(alias, model, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 候选顺序表示部署优先级。请求发送失败后不会继续尝试下一项。
            foreach (var candidate in candidates)
            {
                if (candidate.Enabled && candidate.Resource is not null
                    && options.Resources.TryGetValue(candidate.Resource, out var resource) && resource.Enabled)
                {
                    return new AzureDeploymentTarget(candidate, resource);
                }
            }
        }

        return null;
    }

    internal static Uri? GetApiBase(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.AbsolutePath is not ("/" or "/openai/v1" or "/openai/v1/"))
        {
            return null;
        }

        return new Uri(uri, "/openai/v1/");
    }
}

/// <summary>将部署名和协议与对应资源的地址、密钥配对，供同一次调用的各次尝试使用。</summary>
internal readonly record struct AzureDeploymentTarget(
    AzureDeploymentOptions Deployment, AzureResourceOptions Resource, AzureDeploymentApi? DefaultApi = null)
{
    public AzureDeploymentApi? Api => Deployment.Api ?? DefaultApi;
    public Uri ApiBase => AzureDeploymentRouter.GetApiBase(Resource.Endpoint)!;

    public OpenAICompatibleRequestTarget CreateRequestTarget(string relativePath)
        => new(new Uri(ApiBase, relativePath),
            Deployment.Deployment!, Resource.ApiKey, "api-key");

    public OpenAICompatibleRequestTarget CreateDeploymentRequestTarget(string operationPath)
    {
        var deployment = Uri.EscapeDataString(Deployment.Deployment!);
        var apiVersion = Deployment.ApiVersion ?? "2025-04-01-preview";
        return CreateRequestTarget($"/openai/deployments/{deployment}/{operationPath}?api-version={apiVersion}");
    }
}
