using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

/// <summary>使用 Bearer 令牌向 Chat Completions 端点发送普通和流式聊天请求。</summary>
/// <remarks>
/// OpenAI、DeepSeek 和 Qwen 三个包分别编译这份源码，因此可以单独安装。派生类指定供应商名称、
/// 命名 HTTP 客户端和默认地址。宿主可用 <c>BaseAddress</c> 覆盖默认地址。
/// <para>配置了输出上限时，DeepSeek 和 Qwen 传入 <c>useMaxTokens: true</c>，发送 <c>max_tokens</c>。
/// OpenAI 传入 <c>false</c>，发送 <c>max_completion_tokens</c>。自定义地址不会改变字段名。</para>
/// <para><see cref="OpenAIChatCompletions"/> 负责调用 SDK，<see cref="ChatCompletionsProviderBase"/> 负责并发、超时和响应释放。</para>
/// <para>Azure 由 <c>AzureChatProvider</c> 按部署选择协议和资源密钥。</para>
/// </remarks>
internal abstract class BearerChatProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<AIOptions> options,
    AIProviderConcurrency concurrency,
    TimeProvider timeProvider,
    ILogger logger,
    string defaultBaseAddress,
    bool useMaxTokens)
    : ChatCompletionsProviderBase(httpClientFactory, options, concurrency, timeProvider, logger), IAIChatProvider
{
    /// <summary>按已解析的模型发送消息，通过 Microsoft.Extensions.AI 返回完整回复。</summary>
    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteAsync(model, messages, request, CreateChatCompletions(model).CompleteAsync, cancellationToken);

    /// <summary>创建聊天响应流，开始枚举时才申请并发名额并发送请求。</summary>
    /// <remarks>读到流尾才能确认结束原因，并取得供应商报告的用量。提前停止时须释放枚举器，归还并发名额。</remarks>
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteStreamingAsync(model, messages, request, CreateChatCompletions(model).StreamAsync, cancellationToken);

    // Provider 是单例，同一实例可并发服务多个模型。每次调用单独绑定模型、端点和凭据，重试沿用本次选择。
    private OpenAIChatCompletions CreateChatCompletions(AIResolvedModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAIChatCompletions(GetBaseAddress(defaultBaseAddress),
            model.Model, new ApiKeyCredential(ProviderOptions.ApiKey!), useMaxTokens: useMaxTokens);
    }
}
