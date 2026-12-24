using System.Text.Json;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.OpenAI;
using OpenAI.Responses;
using ChatCall = MS.Microservice.AI.Core.ChatCompletionsProviderBase.ChatCall;

namespace MS.Microservice.AI.Azure;

/// <summary>检查 Azure Responses 的原始事件和响应结构，再根据 SDK 解析出的结果区分完成、截断和拒答。</summary>
internal sealed class AzureResponsesTransport(ChatCall call) : OpenAITransport(call)
{
    internal override bool MultilineEvents => true;

    // SDK 会将缺失的集合转为空集合，映射后无法区分缺失字段和合法的空输出。
    internal override void Inspect(ReadOnlyMemory<byte> payload)
    {
        // Responses 必须收到明确的终态事件。单独的 [DONE] 无法说明生成是完成、截断还是失败。
        if (Call.IsStreaming && payload.Span.SequenceEqual("[DONE]"u8))
        {
            throw InvalidResponse("missing terminal event");
        }
        using var document = JsonDocument.Parse(payload);
        var result = Call.IsStreaming ? ReadEventResponse(document.RootElement) : document.RootElement;
        if (result.ValueKind == JsonValueKind.Undefined)
        {
            return;
        }

        if (result.TryGetProperty("id", out var id))
        {
            ResponseId ??= id.GetString();
        }
        if (!result.TryGetProperty("status", out var state) || state.GetString() is not ("completed" or "incomplete"))
        {
            return;
        }
        if (result.TryGetProperty("incomplete_details", out var details) && details.ValueKind == JsonValueKind.Object &&
            details.TryGetProperty("reason", out var reason) && reason.GetString() == "content_filter")
        {
            throw Failure("content_filter");
        }
        if (!result.TryGetProperty("output", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw InvalidResponse("missing output");
        }
        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("type", out var type) && type.GetString() == "message" &&
                (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array))
            {
                throw InvalidResponse("missing message content");
            }
        }
    }

    private JsonElement ReadEventResponse(JsonElement frame)
    {
        var type = frame.TryGetProperty("type", out var kind) ? kind.GetString() : null;
        if (string.IsNullOrEmpty(type))
        {
            throw InvalidResponse("missing event type");
        }
        if (type == "response.output_text.delta" &&
            (!frame.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.String))
        {
            throw InvalidResponse("missing delta");
        }
        if (!frame.TryGetProperty("response", out var result))
        {
            if (type is "response.completed" or "response.incomplete" or "response.failed" or "response.created")
            {
                throw InvalidResponse("missing response");
            }
            return default;
        }
        if (type is "response.completed" or "response.incomplete" &&
            (!result.TryGetProperty("status", out var status) || type != "response." + status.GetString()))
        {
            throw InvalidResponse("inconsistent terminal event");
        }
        return result;
    }

#pragma warning disable OPENAI001
    internal string Finish(ResponseResult result)
    {
        if (result.Error is not null || result.Status is ResponseStatus.Failed or ResponseStatus.Cancelled)
        {
            throw Failure(result.Error?.Code.ToString());
        }
        foreach (var message in result.OutputItems.OfType<MessageResponseItem>())
        {
            if (message.Role != MessageRole.Assistant)
            {
                throw InvalidResponse("unexpected output role");
            }
            if (message.Content.Any(part => part.Kind == ResponseContentPartKind.OutputText && part.Text is null))
            {
                throw InvalidResponse("missing output text");
            }
            if (message.Content.Any(part => part.Kind == ResponseContentPartKind.Refusal))
            {
                throw Failure("content_filter");
            }
        }
        return (result.Status, result.IncompleteStatusDetails?.Reason.ToString()) switch
        {
            (ResponseStatus.Completed, _) => "stop",
            (ResponseStatus.Incomplete, "max_output_tokens") => "length",
            (ResponseStatus.Incomplete, "content_filter") => throw Failure("content_filter"),
            _ => throw InvalidResponse("unexpected completion status")
        };
    }
#pragma warning restore OPENAI001

    internal AIProviderException Failure(string? code)
    {
        var model = Call.Model;
        var status = (int)Call.Response!.StatusCode;
        return code switch
        {
            "content_filter" or "image_content_policy_violation" => new AIContentSafetyException("Azure Responses refused the output.",
                provider: Call.ProviderName, model: model.Model, scenario: model.Scenario, requestId: Call.Request.RequestId,
                providerRequestId: ProviderRequestId, statusCode: status),
            "rate_limit_exceeded" => new AIRateLimitException("Azure Responses rate limited the request.",
                provider: Call.ProviderName, model: model.Model, scenario: model.Scenario, requestId: Call.Request.RequestId,
                providerRequestId: ProviderRequestId, statusCode: status),
            _ => new AIProviderException("Azure Responses could not generate a response.",
                code == "invalid_prompt" ? AIErrorCodes.InvalidRequest : AIErrorCodes.ProviderUnavailable,
                provider: Call.ProviderName, model: model.Model, scenario: model.Scenario, requestId: Call.Request.RequestId,
                providerRequestId: ProviderRequestId, statusCode: status)
        };
    }
}
