using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Azure;

/// <summary>保存 Azure 资源及部署映射。场景使用模型别名，实际请求使用所选部署的名称。</summary>
internal sealed class AzureOptions
{
    public const string ProviderName = "Azure";
    public const string HttpClientName = "MS.Microservice.AI.Azure";
    public const string ConfigurationPath = "AI:Providers:Azure";

    public Dictionary<string, AzureResourceOptions> Resources { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<AICapability, Dictionary<string, AzureDeploymentOptions[]>> Deployments { get; } = [];
    internal AzureCloudOptions Cloud { get; } = new();
}

internal class AzureResourceOptions
{
    public bool Enabled { get; set; } = true;
    public string? Endpoint
    {
        get; set;
    }
    public string? ApiKey
    {
        get; set;
    }
    public string? ApiKeySecretName
    {
        get; set;
    }
}

internal sealed class AzureDeploymentOptions
{
    public bool Enabled { get; set; } = true;
    public string? Resource
    {
        get; set;
    }
    public string? Deployment
    {
        get; set;
    }
    public AzureDeploymentApi? Api
    {
        get; set;
    }
    public string? ApiVersion
    {
        get; set;
    }
    /// <summary>指定 Chat Completions 的输出上限字段。Responses 使用自己的 <c>max_output_tokens</c> 字段。</summary>
    public string? MaxTokenParameter
    {
        get; set;
    }
}

internal enum AzureDeploymentApi
{
    ChatCompletions = 1,
    Responses,
    Deployment,
    OpenAIV1,
}

internal sealed class AzureResourceSecrets(IAISecretProvider secrets) : IPostConfigureOptions<AzureOptions>
{
    public void PostConfigure(string? name, AzureOptions options)
    {
        foreach (var (resourceName, resource) in options.Resources)
        {
            if (resource.Enabled && string.IsNullOrWhiteSpace(resource.ApiKey))
            {
                resource.ApiKey = secrets.GetSecret(new AISecretRequest
                {
                    Provider = $"Azure__Resources__{resourceName}",
                    SecretName = resource.ApiKeySecretName,
                });
            }
        }
    }
}
