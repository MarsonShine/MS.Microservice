using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

/// <summary>在校验 AI 选项时检查 OpenAI 的连接配置。</summary>
public sealed class OpenAIOptionsValidator : IValidateOptions<AIOptions>
{
    /// <summary>检查启用状态、密钥和服务地址。未指定地址时使用 OpenAI 的默认地址。</summary>
    public ValidateOptionsResult Validate(string? name, AIOptions options)
    {
        return AIProviderRegistrationValidation.ValidateProvider(options, OpenAIProviderDefaults.ProviderName, OpenAIProviderDefaults.DefaultBaseAddress);
    }
}