using Microsoft.Extensions.Options;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.DeepSeek;

/// <summary>检查 DeepSeek 的连接配置，并拒绝将语音或图像场景绑定到只提供聊天的 DeepSeek 服务。</summary>
public sealed class DeepSeekOptionsValidator : IValidateOptions<AIOptions>
{
    /// <summary>先检查供应商配置，检查通过后汇总不受支持的媒体场景。</summary>
    public ValidateOptionsResult Validate(string? name, AIOptions options)
    {
        var baseResult = AIProviderRegistrationValidation.ValidateProvider(options, DeepSeekProviderDefaults.ProviderName, DeepSeekProviderDefaults.DefaultBaseAddress);
        if (baseResult.Failed)
        {
            return baseResult;
        }

        var failures = new List<string>();
        AddUnsupportedCapabilityFailures(options.Models.Tts, static model => model.Provider, failures, "Tts");
        AddUnsupportedCapabilityFailures(options.Models.Asr, static model => model.Provider, failures, "Asr");
        AddUnsupportedCapabilityFailures(options.Models.ImageGeneration, static model => model.Provider, failures, "ImageGeneration");
        AddUnsupportedCapabilityFailures(options.Models.ImageEdit, static model => model.Provider, failures, "ImageEdit");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void AddUnsupportedCapabilityFailures<TModelOptions>(
        IDictionary<string, TModelOptions> models,
        Func<TModelOptions, string> getProvider,
        ICollection<string> failures,
        string capabilitySection)
        where TModelOptions : class
    {
        foreach (var model in models)
        {
            if (string.Equals(getProvider(model.Value), DeepSeekProviderDefaults.ProviderName, StringComparison.OrdinalIgnoreCase))
            {
                failures.Add($"AI:Models:{capabilitySection}:{model.Key} cannot use provider '{DeepSeekProviderDefaults.ProviderName}' because it currently supports chat only.");
            }
        }
    }
}
