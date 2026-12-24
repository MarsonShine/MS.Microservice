using System.Net.Http.Headers;
using System.Text.Json;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

// 每次调用独享响应标识和流状态。实际连接由命名客户端管理，所有物理重试都经过 ChatCall。
internal sealed class OpenAIChatTransport(ChatCompletionsProviderBase.ChatCall call, AIProviderRegistrationOptions options)
    : HttpMessageHandler
{
    private const string Provider = OpenAIProviderDefaults.ProviderName;
    private string? _headerRequestId;
    private string? _finish;

    internal string? ResponseId
    {
        get; private set;
    }
    internal string? ProviderRequestId => _headerRequestId ?? ResponseId;
    internal bool HasFinishReason => _finish is not null;
    internal bool SawDone
    {
        get; private set;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var response = await call.SendAsync(() => CreateAttempt(request, body), cancellationToken).ConfigureAwait(false);
        _headerRequestId = AIProviderErrors.GetProviderRequestId(response);

        // SDK 会单独释放内容流。原始响应仍由 ChatCall 持有，确保清理失败不会覆盖读取错误。
        HttpContent content;
        if (call.IsStreaming)
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            content = new StreamContent(new OpenAIChatStream(stream, options.MaxStreamLineCharacters, this));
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
        foreach (var header in options.Headers)
        {
            attempt.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        return attempt;
    }

    // SDK 在映射时会丢弃正文中的 error，MEAI 则会沿用第一次收到的结束原因。
    // 只在映射前检查这些证据。文本、用量和消息的转换仍由 SDK 与 MEAI 负责。
    internal void Inspect(ReadOnlyMemory<byte> payload)
    {
        if (call.IsStreaming && payload.Span.SequenceEqual("[DONE]"u8))
        {
            SawDone = true;
            return;
        }

        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw InvalidResponse("invalid chat payload");
        }
        if (root.TryGetProperty("id"u8, out var id) && id.ValueKind == JsonValueKind.String)
        {
            ResponseId ??= id.GetString();
        }
        var hasChoices = root.TryGetProperty("choices"u8, out var choices) && choices.ValueKind == JsonValueKind.Array;
        var choice = hasChoices && choices.GetArrayLength() > 0 ? choices[0] : default;
        var finish = choice.ValueKind == JsonValueKind.Object && choice.TryGetProperty("finish_reason"u8, out var reason)
            && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;

        if (HasError(root) || HasError(choice) || finish == "error")
        {
            throw new AIProviderException("OpenAI reported a chat generation failure.", AIErrorCodes.ProviderUnavailable,
                provider: Provider, model: call.Model.Model, scenario: call.Model.Scenario, requestId: call.Request.RequestId,
                providerRequestId: ProviderRequestId, statusCode: (int)call.Response!.StatusCode);
        }
        ValidateUsage(root);
        if (call.IsStreaming && hasChoices && choices.GetArrayLength() == 0)
        {
            return;
        }
        if (choice.ValueKind != JsonValueKind.Object || (!call.IsStreaming &&
            (!choice.TryGetProperty("message"u8, out var message) || message.ValueKind != JsonValueKind.Object)))
        {
            throw InvalidResponse("invalid chat choice");
        }
        if (finish is not null && _finish is not null && _finish != finish)
        {
            throw InvalidResponse("conflicting finish reasons");
        }
        _finish ??= finish;
    }

    private static void ValidateUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage"u8, out var usage) || usage.ValueKind == JsonValueKind.Null)
        {
            return;
        }
        if (usage.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Invalid OpenAI chat usage.");
        }

        // SDK 遇到计数溢出会抛 FormatException，网关无法确认发送。沿用响应 JSON 错误的处理路径。
        foreach (var field in usage.EnumerateObject())
        {
            if (field.Name is "prompt_tokens" or "completion_tokens" or "total_tokens" &&
                (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt32(out _)))
            {
                throw new JsonException("Invalid OpenAI chat token count.");
            }
        }
    }

    private static bool HasError(JsonElement value)
        => value.ValueKind == JsonValueKind.Object && value.TryGetProperty("error"u8, out var error) &&
            error.ValueKind == JsonValueKind.Object;

    internal AIProviderException InvalidResponse(string reason)
        => new($"OpenAI returned an invalid chat response ({reason}).", AIErrorCodes.ResponseInvalid,
            provider: Provider, model: call.Model.Model, scenario: call.Model.Scenario, requestId: call.Request.RequestId,
            providerRequestId: ProviderRequestId, statusCode: (int)call.Response!.StatusCode);

    internal AIProviderException LineLimitExceeded(HttpRequestException error)
        => AIResponseReader.LimitExceeded(Provider, AICapability.Chat, call.Model, call.Request.RequestId,
            call.Response!, ProviderRequestId, "streaming line character", error);
}
