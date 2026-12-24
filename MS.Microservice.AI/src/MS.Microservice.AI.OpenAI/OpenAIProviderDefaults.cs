namespace MS.Microservice.AI.OpenAI;

/// <summary>定义 OpenAI 的注册名称和默认服务地址。配置模型时使用 <c>ProviderName</c>，定制 HTTP 处理器时使用 <c>HttpClientName</c>。</summary>
public static class OpenAIProviderDefaults
{
    public const string ProviderName = "OpenAI";
    public const string HttpClientName = "MS.Microservice.AI.OpenAI";
    /// <summary>未指定服务地址时使用的 API 根路径。SDK 会在此路径下追加 <c>chat/completions</c>。</summary>
    public const string DefaultBaseAddress = "https://api.openai.com/v1/";
}