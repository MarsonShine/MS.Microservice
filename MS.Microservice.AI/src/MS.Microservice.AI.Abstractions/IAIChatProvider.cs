using Microsoft.Extensions.AI;

namespace MS.Microservice.AI.Abstractions;

/// <summary>按已解析的路由发送聊天请求，供通用路由和自行管理请求预算的 Agent 使用。</summary>
public interface IAIChatProvider
{
    /// <summary>返回在 AI:Providers 中配置的供应商名称。</summary>
    string Name
    {
        get;
    }

    /// <summary>使用指定模型和重试上限发送消息，返回模型的完整回复。</summary>
    ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions options, CancellationToken cancellationToken = default);

    /// <summary>按到达顺序返回文本和终态信息。调用方须在完成或提前退出时释放枚举器。</summary>
    IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions options, CancellationToken cancellationToken = default);
}
