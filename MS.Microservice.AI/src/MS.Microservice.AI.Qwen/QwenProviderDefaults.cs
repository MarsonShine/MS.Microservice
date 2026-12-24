namespace MS.Microservice.AI.Qwen;

/// <summary>定义 Qwen 的注册名称、命名 HTTP 客户端以及兼容接口和多模态接口各自的默认地址。</summary>
public static class QwenProviderDefaults
{
    public const string ProviderName = "Qwen";
    public const string HttpClientName = "MS.Microservice.AI.Qwen";
    public const string DefaultBaseAddress = "https://dashscope.aliyuncs.com/compatible-mode/v1/";

    /// <summary>在 <see cref="MS.Microservice.AI.Core.AIProviderRegistrationOptions.Endpoints"/> 中使用此键为参考图编辑指定绝对地址。</summary>
    public const string MultimodalGenerationEndpointKey = "MultimodalGeneration";

    /// <summary>参考图编辑使用的默认多模态地址。修改兼容接口的 <c>BaseAddress</c> 不会改变此地址。</summary>
    public const string DefaultMultimodalGenerationEndpoint = "https://dashscope.aliyuncs.com/api/v1/services/aigc/multimodal-generation/generation";
}