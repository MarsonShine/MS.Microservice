using Microsoft.Extensions.AI;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.Threading;

namespace MS.Microservice.AI.Core;

internal abstract partial class OpenAICompatibleChatProviderBase : IAIChatProvider
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;
    private readonly AIProviderRegistrationOptions _providerOptions;
    private readonly SemaphoreSlim _concurrencyGate;

    protected OpenAICompatibleChatProviderBase(
        IHttpClientFactory httpClientFactory,
        IOptions<AIOptions> options,
        AIProviderConcurrency concurrency,
        TimeProvider timeProvider,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(concurrency);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClientFactory = httpClientFactory;
        _logger = logger;
        TimeProvider = timeProvider;

        if (!AIOptionsLookup.TryGetProvider(options.Value, Name, out var providerOptions))
        {
            throw new AIConfigurationException($"AI provider '{Name}' is not configured under AI:Providers.");
        }

        _providerOptions = providerOptions;
        _concurrencyGate = concurrency.GetRequired(Name);
    }

    public abstract string Name
    {
        get;
    }

    protected abstract string HttpClientName
    {
        get;
    }

    protected abstract string DefaultBaseAddress
    {
        get;
    }

    protected TimeProvider TimeProvider
    {
        get;
    }

    protected virtual string RelativeChatCompletionsPath => "chat/completions";

    protected virtual (OpenAICompatibleRequestTarget Target, bool UseMaxCompletionTokens) ResolveTarget(
        AIResolvedModel model, string relativePath)
        => (new(new Uri(new Uri(GetBaseAddress()), relativePath), model.Model, _providerOptions.ApiKey), false);

    public async ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(request);

        using var lease = await _concurrencyGate.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var startedAt = TimeProvider.GetTimestamp();
        using var activity = StartActivity(model, request, isStreaming: false);

        try
        {
            var response = await SendWithRetryAsync(model, messages, request, isStreaming: false,
                (httpResponse, token) => ParseChatCompletionResponseAsync(httpResponse, model, request, token),
                cancellationToken).ConfigureAwait(false);

            activity?.SetStatus(ActivityStatusCode.Ok);
            return response;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            _logger.LogWarning("AI provider {Provider} chat request failed for model {Model}: {FailureType}.", Name, model.Model, exception.GetType().Name);
            throw;
        }
        finally
        {
            ChatCompleted(_logger, Name, TimeProvider.GetElapsedTime(startedAt).TotalMilliseconds, model.Model);
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(request);
        using var lease = await _concurrencyGate.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var startedAt = TimeProvider.GetTimestamp();
        using var activity = StartActivity(model, request, isStreaming: true);
        using var timeout = new CancellationTokenSource(model.Timeout, TimeProvider);
        using var streamCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        HttpResponseMessage? stream = null;
        var readFailed = false;
        try
        {
            try
            {
                stream = await SendWithRetryAsync(model, messages, request, isStreaming: true,
                    static (response, _) => Task.FromResult(response), streamCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw StreamTimeout(model, request, exception);
            }
            await using var parser = ParseStreamAsync(stream, model, request, streamCancellation.Token).GetAsyncEnumerator();
            while (true)
            {
                bool next;
                try
                {
                    next = await parser.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    readFailed = true;
                    if (error is OperationCanceledException && !cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
                    {
                        throw StreamTimeout(model, request, error);
                    }
                    throw;
                }
                if (!next)
                {
                    break;
                }

                yield return parser.Current;
            }
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
        finally
        {
            if (stream is null || readFailed)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }
            if (stream is not null)
            {
                DisposeResponse(stream, preserveFailure: readFailed);
            }

            ChatCompleted(_logger, Name, TimeProvider.GetElapsedTime(startedAt).TotalMilliseconds, model.Model);
        }
    }

    private AITimeoutException StreamTimeout(AIResolvedModel model, AIChatOptions request, Exception exception)
        => new($"AI provider '{Name}' stream timed out.", provider: Name, model: model.Model,
            scenario: model.Scenario, requestId: request.RequestId, innerException: exception);
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message = "AI provider {Provider} chat stream completed in {ElapsedMilliseconds}ms for model {Model}.")]
    private static partial void ChatCompleted(ILogger logger, string provider, double elapsedMilliseconds, string model);

    private Activity? StartActivity(AIResolvedModel model, AIChatOptions request, bool isStreaming)
    {
        var activity = AIActivitySource.Instance.StartActivity("ai.chat", ActivityKind.Client);
        if (activity is null)
        {
            return null;
        }

        activity.SetTag("gen_ai.provider", Name);
        activity.SetTag("gen_ai.request.model", model.Model);
        activity.SetTag("gen_ai.operation.name", "chat");
        activity.SetTag("ms.ai.scenario", model.Scenario);
        activity.SetTag("ms.ai.streaming", isStreaming);
        activity.SetTag("ms.ai.request_id", request.RequestId);
        return activity;
    }

    private Task<TResult> SendWithRetryAsync<TResult>(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, bool isStreaming, Func<HttpResponseMessage, CancellationToken, Task<TResult>> read,
        CancellationToken cancellationToken)
        => AIHttpExecution.ExecuteAsync(Name, AICapability.Chat, model, request.RequestId, TimeProvider, async token =>
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var message = CreateHttpRequestMessage(model, messages, request, isStreaming);
            var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            var succeeded = false;
            try
            {
                if (!isStreaming || !response.IsSuccessStatusCode)
                {
                    await AIResponseReader.BufferAsync(response, _providerOptions, Name, AICapability.Chat,
                        model, request.RequestId, token).ConfigureAwait(false);
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw await AIProviderErrors.CreateAsync(Name, response, AICapability.Chat, model, request.RequestId, token)
                        .ConfigureAwait(false);
                }

                var result = await read(response, token).ConfigureAwait(false);
                succeeded = true;
                return result;
            }
            finally
            {
                // 只有流式握手成功后，响应的释放责任才交给枚举器。
                if (!isStreaming || !succeeded)
                {
                    DisposeResponse(response, preserveFailure: !succeeded);
                }
            }
        }, cancellationToken);

    private void DisposeResponse(HttpResponseMessage response, bool preserveFailure)
    {
        try
        {
            response.Dispose();
        }
        catch (Exception error) when (preserveFailure)
        {
            _logger.LogWarning("AI provider {Provider} failed to dispose a chat response: {FailureType}.", Name, error.GetType().Name);
        }
    }

    private HttpRequestMessage CreateHttpRequestMessage(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, bool isStreaming)
    {
        var (target, useMaxCompletionTokens) = ResolveTarget(model, RelativeChatCompletionsPath);
        var payload = new
        {
            target.Model,
            Messages = messages.Select(message => new { Role = message.Role.Value, Content = message.Text }).ToArray(),
            model.Temperature,
            model.TopP,
            MaxTokens = useMaxCompletionTokens ? null : model.MaxOutputTokens,
            MaxCompletionTokens = useMaxCompletionTokens ? model.MaxOutputTokens : null,
            Stream = isStreaming,
            StreamOptions = isStreaming ? new
            {
                IncludeUsage = true
            } : null,
            ResponseFormat = MapResponseFormat(request.ResponseFormat, request.Strict)
        };
        var requestMessage = target.CreateRequest(isStreaming ? "text/event-stream" : "application/json", _providerOptions.Headers);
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

    private async Task<ChatResponse> ParseChatCompletionResponseAsync(
        HttpResponseMessage httpResponse,
        AIResolvedModel model,
        AIChatOptions request,
        CancellationToken cancellationToken)
    {
        Completion? envelope;
        try
        {
            envelope = await httpResponse.Content.ReadFromJsonAsync<Completion>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException error)
        {
            // 组装请求和解析响应都可能抛出 JsonException。保留异常类型，并附上 HTTP 状态码，网关才能确认请求已经发出。
            error.Data[nameof(HttpStatusCode)] = httpResponse.StatusCode;
            throw;
        }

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

    private async IAsyncEnumerable<ChatResponseUpdate> ParseStreamAsync(
        HttpResponseMessage httpResponse,
        AIResolvedModel model,
        AIChatOptions request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var responseStream = await httpResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(responseStream, leaveOpen: true);
        var lines = new AIResponseReader.BoundedLineReader(reader, _providerOptions.MaxStreamLineCharacters);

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

    private string GetBaseAddress()
    {
        var baseAddress = string.IsNullOrWhiteSpace(_providerOptions.BaseAddress)
            ? DefaultBaseAddress
            : _providerOptions.BaseAddress;

        return baseAddress.EndsWith('/') ? baseAddress : $"{baseAddress}/";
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
