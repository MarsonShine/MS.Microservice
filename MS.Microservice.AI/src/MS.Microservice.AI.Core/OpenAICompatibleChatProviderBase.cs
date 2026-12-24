using Microsoft.Extensions.AI;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

internal abstract class OpenAICompatibleChatProviderBase : ChatCompletionsProviderBase, IAIChatProvider
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    protected OpenAICompatibleChatProviderBase(
        IHttpClientFactory httpClientFactory,
        IOptions<AIOptions> options,
        AIProviderConcurrency concurrency,
        TimeProvider timeProvider,
        ILogger logger)
        : base(httpClientFactory, options, concurrency, timeProvider, logger)
    {
    }

    protected abstract string DefaultBaseAddress
    {
        get;
    }

    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteAsync(model, messages, request, CompleteAsync, cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
        => ExecuteStreamingAsync(model, messages, request, StreamAsync, cancellationToken);

    private HttpRequestMessage CreateHttpRequestMessage(ChatCall call)
    {
        var model = call.Model;
        var request = call.Request;
        var isStreaming = call.IsStreaming;
        var target = new OpenAICompatibleRequestTarget(new Uri(GetBaseAddress(DefaultBaseAddress), "chat/completions"),
            model.Model, ProviderOptions.ApiKey);
        var payload = new
        {
            target.Model,
            Messages = call.Messages.Select(message => new { Role = message.Role.Value, Content = message.Text }).ToArray(),
            model.Temperature,
            model.TopP,
            MaxTokens = model.MaxOutputTokens,
            Stream = isStreaming,
            StreamOptions = isStreaming ? new
            {
                IncludeUsage = true
            } : null,
            ResponseFormat = MapResponseFormat(request.ResponseFormat, request.Strict)
        };
        var requestMessage = target.CreateRequest(isStreaming ? "text/event-stream" : "application/json", ProviderOptions.Headers);
        requestMessage.Content = JsonContent.Create(payload, options: SerializerOptions);
        return requestMessage;
    }

    private static object? MapResponseFormat(ChatResponseFormat? format, bool strict) => format switch
    {
        null or ChatResponseFormatText => null,
        ChatResponseFormatJson { Schema: null } => new { Type = "json_object" },
        ChatResponseFormatJson json => new
        {
            Type = "json_schema",
            JsonSchema = new
            {
                Name = json.SchemaName,
                Strict = strict,
                json.Schema
            }
        },
        _ => throw new AIConfigurationException($"Unsupported chat response format '{format}'.")
    };

    private async Task<ChatResponse> CompleteAsync(ChatCall call, CancellationToken cancellationToken)
    {
        var model = call.Model;
        var request = call.Request;
        var httpResponse = await call.SendAsync(() => CreateHttpRequestMessage(call), cancellationToken).ConfigureAwait(false);
        var envelope = await httpResponse.Content.ReadFromJsonAsync<Completion>(SerializerOptions, cancellationToken).ConfigureAwait(false);

        var providerRequestId = AIProviderErrors.GetProviderRequestId(httpResponse) ?? envelope?.Id;
        if (envelope is null || ReadChoice(envelope, model, request, httpResponse.StatusCode, providerRequestId) is not { } choice)
        {
            throw new AIProviderException(
                $"AI provider '{Name}' returned an empty chat response.",
                AIErrorCodes.ResponseInvalid,
                provider: Name,
                model: model.Model,
                scenario: model.Scenario,
                requestId: request.RequestId,
                providerRequestId: providerRequestId,
                statusCode: (int)httpResponse.StatusCode);
        }

        return ChatResult.Response(Name, envelope.Model ?? model.Model, providerRequestId, envelope.Id,
            choice.Message?.Content ?? string.Empty, choice.FinishReason, envelope.Usage?.ToUsageDetails());
    }

    private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(ChatCall call,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var model = call.Model;
        var request = call.Request;
        var httpResponse = await call.SendAsync(() => CreateHttpRequestMessage(call), cancellationToken).ConfigureAwait(false);
        var responseStream = await httpResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(responseStream, leaveOpen: true);
        var lines = new AIResponseReader.BoundedLineReader(reader, ProviderOptions.MaxStreamLineCharacters);

        var sawDone = false;
        UsageDetails? usage = null;
        string? responseId = null;
        string? finishReason = null;
        var providerRequestId = AIProviderErrors.GetProviderRequestId(httpResponse);
        var resolvedModelName = model.Model;

        while (true)
        {
            string? line;
            try
            {
                line = await lines.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
            {
                throw AIResponseReader.LimitExceeded(Name, AICapability.Chat, model, request.RequestId,
                    httpResponse, providerRequestId, "streaming line character", exception);
            }
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var payload = line[5..].Trim();
            if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
            {
                sawDone = true;
                break;
            }

            var envelope = JsonSerializer.Deserialize<Completion>(payload, SerializerOptions)
                ?? throw new AIProviderException(
                    $"AI provider '{Name}' returned an invalid streaming payload.",
                    AIErrorCodes.ResponseInvalid,
                    provider: Name,
                    model: model.Model,
                    scenario: model.Scenario,
                    requestId: request.RequestId,
                    providerRequestId: providerRequestId);
            responseId ??= envelope.Id;
            providerRequestId ??= envelope.Id;
            resolvedModelName = envelope.Model ?? resolvedModelName;
            usage = envelope.Usage?.ToUsageDetails() ?? usage;

            var choice = ReadChoice(envelope, model, request, httpResponse.StatusCode, providerRequestId);
            if (choice is null)
            {
                continue;
            }

            finishReason ??= choice.FinishReason;

            var deltaText = choice.Delta?.Content ?? string.Empty;
            if (deltaText.Length == 0)
            {
                continue;
            }

            yield return ChatResult.Update(Name, resolvedModelName, providerRequestId, responseId, text: deltaText);
        }

        if (!sawDone && string.IsNullOrWhiteSpace(finishReason))
        {
            throw new AIProviderException($"AI provider '{Name}' stream ended before a completion marker.",
                        AIErrorCodes.ResponseInvalid, provider: Name, model: model.Model, scenario: model.Scenario,
                        requestId: request.RequestId, providerRequestId: providerRequestId);
        }

        yield return ChatResult.Update(Name, resolvedModelName, providerRequestId, responseId,
            finish: finishReason ?? "stop", usage: usage);
    }

    private Choice? ReadChoice(Completion envelope, AIResolvedModel model,
        AIChatOptions request, HttpStatusCode statusCode, string? providerRequestId)
    {
        var choices = envelope.Choices;
        var choice = choices is { Count: > 0 } ? choices[0] : null;
        if (envelope.Error.ValueKind == JsonValueKind.Object || choice?.Error.ValueKind == JsonValueKind.Object
            || choice?.FinishReason == "error")
        {
            // 上游可能先返回 200，再在正文或流中报告失败。此时不能把已经生成的片段当作成功结果。
            throw new AIProviderException($"AI provider '{Name}' reported a chat generation failure.",
                AIErrorCodes.ProviderUnavailable, provider: Name, model: model.Model, scenario: model.Scenario,
                requestId: request.RequestId, providerRequestId: providerRequestId, statusCode: (int)statusCode);
        }
        if (choices is null || (choices.Count != 0 && choice is null))
        {
            throw new AIProviderException($"AI provider '{Name}' returned an invalid chat choice.",
                AIErrorCodes.ResponseInvalid, provider: Name, model: model.Model, scenario: model.Scenario,
                requestId: request.RequestId, providerRequestId: providerRequestId, statusCode: (int)statusCode);
        }
        return choice;
    }

    private sealed class Completion
    {
        public JsonElement Error
        {
            get; init;
        }
        public string? Id
        {
            get; init;
        }
        public string? Model
        {
            get; init;
        }
        public List<Choice?>? Choices { get; init; } = [];
        public TokenUsage? Usage
        {
            get; init;
        }
    }

    private sealed record Choice(TextPart? Message = null, TextPart? Delta = null,
        string? FinishReason = null, JsonElement Error = default);

    private sealed record TextPart(string? Content = null);

    private sealed record TokenUsage(int PromptTokens = 0, int CompletionTokens = 0, int TotalTokens = 0)
    {
        public UsageDetails ToUsageDetails() => new()
        {
            InputTokenCount = PromptTokens,
            OutputTokenCount = CompletionTokens,
            TotalTokenCount = TotalTokens
        };
    }
}
