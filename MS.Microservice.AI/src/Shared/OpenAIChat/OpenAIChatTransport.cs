using System.Text.Json;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

/// <summary>在 SDK 转换 Chat Completions 响应前检查生成错误，并记录本次调用收到的结束信号。</summary>
internal sealed class OpenAIChatTransport(ChatCompletionsProviderBase.ChatCall call) : OpenAITransport(call)
{
    private string? _finish;
    internal bool HasFinishReason => _finish is not null;

    // SDK 在映射时会丢弃正文中的 error，MEAI 则会沿用第一次收到的结束原因。
    // 只在映射前检查这些证据。文本、用量和消息的转换仍由 SDK 与 MEAI 负责。
    internal override void Inspect(ReadOnlyMemory<byte> payload)
    {
        if (Call.IsStreaming && payload.Span.SequenceEqual("[DONE]"u8))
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

        // DeepSeek 的两种中断原因不在 SDK 枚举中。先判定生成失败，保留状态和请求号，避免交付同帧的残缺答案。
        if (HasError(root) || HasError(choice) || finish is "error" or "aborted" or "insufficient_system_resource")
        {
            throw new AIProviderException($"{Call.ProviderName} reported a chat generation failure.", AIErrorCodes.ProviderUnavailable,
                provider: Call.ProviderName, model: Call.Model.Model, scenario: Call.Model.Scenario, requestId: Call.Request.RequestId,
                providerRequestId: ProviderRequestId, statusCode: (int)Call.Response!.StatusCode);
        }
        ValidateUsage(root);
        // 流末的用量帧可以只有 usage 和空 choices。交给 SDK 读取计数，保留先前的结束原因。
        if (Call.IsStreaming && hasChoices && choices.GetArrayLength() == 0)
        {
            return;
        }
        if (choice.ValueKind != JsonValueKind.Object || (!Call.IsStreaming &&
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
            throw new JsonException("Invalid chat usage.");
        }

        // SDK 遇到计数溢出会抛 FormatException，网关无法确认发送。沿用响应 JSON 错误的处理路径。
        foreach (var field in usage.EnumerateObject())
        {
            if (field.Name is "prompt_tokens" or "completion_tokens" or "total_tokens" &&
                (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt32(out _)))
            {
                throw new JsonException("Invalid chat token count.");
            }
        }
    }

    private static bool HasError(JsonElement value)
        => value.ValueKind == JsonValueKind.Object && value.TryGetProperty("error"u8, out var error) &&
            error.ValueKind == JsonValueKind.Object;
}
