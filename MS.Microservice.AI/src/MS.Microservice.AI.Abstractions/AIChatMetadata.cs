namespace MS.Microservice.AI.Abstractions;

/// <summary>标识聊天结果和流式更新中由供应商提供的附加信息。</summary>
public static class AIChatMetadata
{
    /// <summary>实际处理请求的供应商名称。</summary>
    public const string Provider = "ms.ai.provider";

    /// <summary>供应商的请求跟踪号。响应正文的标识单独保存在 ResponseId。</summary>
    public const string ProviderRequestId = "ms.ai.provider_request_id";
}
