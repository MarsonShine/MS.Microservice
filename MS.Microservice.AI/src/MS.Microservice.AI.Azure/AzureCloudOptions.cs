using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.Azure;

/// <summary>保存宿主按能力提供的 AzureCloud 配置。聊天和图像路由通过分组是否为空决定使用哪组部署映射。</summary>
internal sealed class AzureCloudOptions
{
    public AzureCloudModelOptions? Chat
    {
        get; set;
    }
    public AzureSpeechTtsOptions? Tts
    {
        get; set;
    }
    public AzureCloudModelOptions? Image
    {
        get; set;
    }

    public bool IsConfigured => Chat is not null || Tts is not null || Image is not null;
}

internal sealed class AzureCloudModelOptions
{
    public Dictionary<string, AzureCloudResourceOptions> Resources { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AzureDeploymentOptions> Models { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class AzureCloudResourceOptions : AzureResourceOptions
{
    public string? Secret
    {
        get => ApiKey; set => ApiKey = value;
    }
}

/// <summary>为使用 AzureCloud 的宿主补齐 Azure 注册。启用语音合成时保留宿主已有的默认 TTS 场景。</summary>
internal sealed class AzureCloudRegistration(IOptions<AzureOptions> azure) : IPostConfigureOptions<AIOptions>
{
    public void PostConfigure(string? name, AIOptions options)
    {
        var cloud = azure.Value.Cloud;
        if (!cloud.IsConfigured)
        {
            return;
        }

        if (!AIOptionsLookup.TryGetProvider(options, AzureOptions.ProviderName, out var provider))
        {
            provider = new AIProviderRegistrationOptions();
            options.Providers.Add(AzureOptions.ProviderName, provider);
        }

        if (provider.Enabled && cloud.Tts is not null && !options.Models.Tts.ContainsKey("Default"))
        {
            options.Models.Tts.Add("Default", new AITtsModelOptions
            {
                Provider = AzureOptions.ProviderName,
                Model = AzureSpeechTtsOptions.ModelAlias,
            });
        }
    }
}
