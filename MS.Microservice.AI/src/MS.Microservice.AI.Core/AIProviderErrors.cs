using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

/// <summary>将非成功 HTTP 响应映射为 AI 异常，供执行层判断是否重试、业务层判断能否切换输出格式。</summary>
internal static partial class AIProviderErrors
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    internal static async Task<AIProviderException> CreateAsync(string name,
        HttpResponseMessage httpResponse,
        AICapability capability,
        AIResolvedModel model,
        string? requestId,
        CancellationToken cancellationToken)
    {
        var responseText = await httpResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var providerRequestId = GetProviderRequestId(httpResponse);
        var retryAfter = GetRetryAfter(httpResponse.Headers.RetryAfter);
        var statusCode = (int)httpResponse.StatusCode;

        var envelope = TryDeserializeError(responseText);
        var message = envelope?.Error?.Message?.Trim();
        var providerCode = envelope?.Error?.Code?.Trim() ?? envelope?.Error?.Type?.Trim();

        // 部分端点只返回顶层错误。补读请求号和错误信息时，保留 error 对象里已有的错误码。
        if (string.IsNullOrWhiteSpace(message))
        {
            var topLevel = TryDeserializeTopLevelError(responseText);
            if (topLevel is not null)
            {
                message = topLevel.Message?.Trim();
                providerCode ??= topLevel.Code?.Trim();
                providerRequestId ??= topLevel.RequestId?.Trim();
            }
        }

        if (IsContentSafetyError(capability, providerCode, message))
        {
            return new AIContentSafetyException(
                message ?? $"AI provider '{name}' filtered the request or response content.",
                capability,
                provider: name,
                model: model.Model,
                scenario: model.Scenario,
                requestId: requestId,
                providerRequestId: providerRequestId,
                statusCode: statusCode);
        }

        if (httpResponse.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new AIRateLimitException(
                message ?? $"AI provider '{name}' rate limited the request.",
                capability,
                provider: name,
                model: model.Model,
                scenario: model.Scenario,
                requestId: requestId,
                providerRequestId: providerRequestId,
                statusCode: statusCode,
                retryAfter: retryAfter);
        }

        var errorCode = httpResponse.StatusCode switch
        {
            HttpStatusCode.BadRequest when capability == AICapability.Chat &&
                IsUnsupportedResponseFormat(providerCode, envelope?.Error?.Parameter, message) => AIErrorCodes.UnsupportedResponseFormat,
            HttpStatusCode.BadRequest => AIErrorCodes.InvalidRequest,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AIErrorCodes.ProviderAuthenticationFailed,
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => AIErrorCodes.ProviderTimeout,
            _ => AIErrorCodes.ProviderUnavailable,
        };

        return new AIProviderException(
            message ?? $"AI provider '{name}' request failed with status code {(int)httpResponse.StatusCode}.",
            errorCode,
            capability,
            provider: name,
            model: model.Model,
            scenario: model.Scenario,
            requestId: requestId,
            providerRequestId: providerRequestId,
            statusCode: statusCode,
            isTransient: IsTransient(httpResponse.StatusCode),
            retryAfter: retryAfter,
            innerException: string.IsNullOrWhiteSpace(providerCode)
                ? null
                : new InvalidOperationException($"Provider code: {providerCode}"));
    }

    internal static string? GetProviderRequestId(HttpResponseMessage response)
    {
        return GetHeaderValue(response.Headers, "x-request-id")
            ?? GetHeaderValue(response.Headers, "request-id")
            ?? GetHeaderValue(response.Headers, "x-openai-request-id")
            ?? GetHeaderValue(response.Headers, "apim-request-id")
            ?? GetHeaderValue(response.Headers, "x-dashscope-request-id");
    }

    // 先看错误码和参数名。把 Schema 关键字错误当成模型限制，会让后续出题跳过可用的格式。
    private static bool IsUnsupportedResponseFormat(string? code, JsonElement? parameter, string? message) =>
        code?.ToLowerInvariant() switch
        {
            AIErrorCodes.UnsupportedResponseFormat => true,
            "invalid_json_schema" => false,
            "unsupported_parameter" or "unknown_parameter" when parameter is { ValueKind: JsonValueKind.String } name =>
                name.GetString() is "response_format" or "text.format",
            _ => message is not null && UnsupportedFormatMessage().IsMatch(message),
        };

    // 仅有错误描述时，匹配 “unsupported response_format” 和 “json_schema is not supported” 这两类表述，排除子字段路径。
    private const string FormatName = @"(?<![\w.])(?:response_format|text\.format|json_schema|json[ _]object)\b(?!\.\w)";

    [GeneratedRegex(
        """\b(?:unsupported(?: parameter)?|unknown parameter|not support)\b:?\s*(?:the\s+)?['"`]?""" + FormatName +
        "|" + FormatName + """['"`]?\s+(?:is\s+)?(?:unsupported|not supported)\b""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnsupportedFormatMessage();

    private static OpenAICompatibleErrorEnvelope? TryDeserializeError(string responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<OpenAICompatibleErrorEnvelope>(responseText, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static TopLevelProviderError? TryDeserializeTopLevelError(string responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TopLevelProviderError>(responseText, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsContentSafetyError(AICapability capability, string? providerCode, string? message)
    {
        if (capability == AICapability.Chat && providerCode is "DataInspectionFailed" or "data_inspection_failed")
        {
            return true;
        }

        var value = $"{providerCode} {message}";
        return value.Contains("content_filter", StringComparison.OrdinalIgnoreCase)
            || value.Contains("content policy", StringComparison.OrdinalIgnoreCase)
            || value.Contains("safety", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTransient(HttpStatusCode statusCode)
    {
        return statusCode == HttpStatusCode.RequestTimeout
            || statusCode == HttpStatusCode.TooManyRequests
            || statusCode == HttpStatusCode.BadGateway
            || statusCode == HttpStatusCode.ServiceUnavailable
            || statusCode == HttpStatusCode.GatewayTimeout
            || (int)statusCode >= 500;
    }

    private static TimeSpan? GetRetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is not null)
        {
            return retryAfter.Delta.Value;
        }

        if (retryAfter?.Date is not null)
        {
            var delay = retryAfter.Date.Value - DateTimeOffset.UtcNow;
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }

        return null;
    }

    private static string? GetHeaderValue(HttpHeaders headers, string name)
    {
        return headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
    }

    private sealed class OpenAICompatibleErrorEnvelope
    {
        [JsonPropertyName("error")]
        public OpenAICompatibleError? Error
        {
            get; init;
        }
    }

    private sealed class OpenAICompatibleError
    {
        [JsonPropertyName("message")]
        public string? Message
        {
            get; init;
        }

        [JsonPropertyName("param")]
        public JsonElement Parameter
        {
            get; init;
        }

        [JsonPropertyName("type")]
        public string? Type
        {
            get; init;
        }

        [JsonPropertyName("code")]
        public string? Code
        {
            get; init;
        }
    }

    /// <summary>
    /// Provider top-level error format: { "code": "...", "message": "...", "request_id": "..." }.
    /// Used as a fallback when the OpenAI-compatible error envelope is absent.
    /// </summary>
    private sealed class TopLevelProviderError
    {
        [JsonPropertyName("code")]
        public string? Code
        {
            get; init;
        }

        [JsonPropertyName("message")]
        public string? Message
        {
            get; init;
        }

        [JsonPropertyName("request_id")]
        public string? RequestId
        {
            get; init;
        }
    }
}
