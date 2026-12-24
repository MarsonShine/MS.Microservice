using System.Net.Http.Headers;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

// 每次调用独享响应标识和流状态。实际连接由命名客户端管理，所有物理重试都经过 ChatCall。
/// <summary>将 SDK 生成的 HTTP 请求交给 Core 执行，并在 SDK 解析前检查响应正文或流式事件。</summary>
internal abstract class OpenAITransport(ChatCompletionsProviderBase.ChatCall call)
    : HttpMessageHandler
{
    private string? _headerRequestId;

    internal string? ResponseId
    {
        get; private protected set;
    }
    internal string? ProviderRequestId => _headerRequestId ?? ResponseId;
    internal virtual bool MultilineEvents => false;
    protected ChatCompletionsProviderBase.ChatCall Call => call;
    /// <summary>检查完整的 JSON 正文或单个 SSE 事件的数据。抛出异常会阻止 SDK 交付这段内容。</summary>
    internal abstract void Inspect(ReadOnlyMemory<byte> payload);
    internal bool SawDone
    {
        get; private protected set;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // HttpRequestMessage 只能发送一次。只读取一次 SDK 生成的正文，每次尝试都用相同字节创建新请求。
        var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var response = await call.SendAsync(() => CreateAttempt(request, body), cancellationToken).ConfigureAwait(false);
        _headerRequestId = AIProviderErrors.GetProviderRequestId(response);

        // SDK 会单独释放内容流。原始响应仍由 ChatCall 持有，确保清理失败不会覆盖读取错误。
        HttpContent content;
        if (call.IsStreaming)
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            content = new StreamContent(new OpenAIChatStream(stream, call.ProviderOptions.MaxStreamLineCharacters, this));
        }
        else
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            Inspect(bytes);
            content = new ByteArrayContent(bytes);
        }
        content.Headers.ContentType = response.Content.Headers.ContentType;
        return new HttpResponseMessage(response.StatusCode) { Content = content };
    }

    private HttpRequestMessage CreateAttempt(HttpRequestMessage request, byte[] body)
    {
        var attempt = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Content = new ByteArrayContent(body)
        };
        attempt.Content.Headers.ContentType = request.Content!.Headers.ContentType;
        foreach (var header in request.Headers)
        {
            attempt.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        attempt.Headers.Accept.Clear();
        attempt.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(call.IsStreaming ? "text/event-stream" : "application/json"));
        foreach (var header in call.ProviderOptions.Headers)
        {
            attempt.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        return attempt;
    }

    internal AIProviderException InvalidResponse(string reason, Exception? error = null)
        => new($"{call.ProviderName} returned an invalid chat response ({reason}).", AIErrorCodes.ResponseInvalid,
            provider: call.ProviderName, model: call.Model.Model, scenario: call.Model.Scenario, requestId: call.Request.RequestId,
            providerRequestId: ProviderRequestId, statusCode: (int)call.Response!.StatusCode, innerException: error);

    internal AIProviderException LineLimitExceeded(HttpRequestException error)
        => AIResponseReader.LimitExceeded(call.ProviderName, AICapability.Chat, call.Model, call.Request.RequestId,
            call.Response!, ProviderRequestId, MultilineEvents ? "streaming line or event character" : "streaming line character", error);
}
