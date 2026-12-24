namespace MS.Microservice.AI.DeepSeek;

/// <summary>定义 DeepSeek 的注册名称和默认服务地址。配置模型时使用 <c>ProviderName</c>，定制 HTTP 处理器时使用 <c>HttpClientName</c>。</summary>
public static class DeepSeekProviderDefaults
{
    public const string ProviderName = "DeepSeek";
    public const string HttpClientName = "MS.Microservice.AI.DeepSeek";
    /// <summary>未指定服务地址时使用的 API 根路径。SDK 会在此路径下追加 <c>chat/completions</c>。</summary>
    public const string DefaultBaseAddress = "https://api.deepseek.com/";
}