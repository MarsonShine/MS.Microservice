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

    protected virtual OpenAICompatibleRequestTarget ResolveTarget(AIResolvedModel model, string relativePath)
        => new(new Uri(new Uri(GetBaseAddress()), relativePath), model.Model, _providerOptions.ApiKey);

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
            var response = await SendWithRetryAsync(
                    model, messages, request,
                    isStreaming: false,
                    async (httpClient, httpRequest, requestCancellationToken) =>
                    {
                        using var httpResponse = await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, requestCancellationToken).ConfigureAwait(false);
                        await AIResponseReader.BufferAsync(httpResponse, _providerOptions, Name, AICapability.Chat,
                            model, request.RequestId, requestCancellationToken).ConfigureAwait(false);
                        return await ParseChatCompletionResponseAsync(httpResponse, model, request, requestCancellationToken).ConfigureAwait(false);
                    },
                    cancellationToken)
                .ConfigureAwait(false);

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
        StreamingResponse? stream = null;
        var completed = false;
        try
        {
            try
            {
                stream = await SendWithRetryAsync(model, messages, request, true, async (client, message, token) =>
                {
                    var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    return await EnsureStreamingResponseAsync(response, model, request, token).ConfigureAwait(false);
                }, streamCancellation.Token).ConfigureAwait(false);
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
                catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
                {
                    throw StreamTimeout(model, request, exception);
                }
                if (!next)
                {
                    break;
                }

                yield return parser.Current;
            }
            completed = true;
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
        finally
        {
            stream?.Response.Dispose();
            if (!completed)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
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

    protected virtual void CustomizeRequest(OpenAICompatibleChatCompletionRequest payload, AIChatOptions request, AIResolvedModel model)
    {
    }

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
        AIChatOptions request, bool isStreaming,
        Func<HttpClient, HttpRequestMessage, CancellationToken, Task<TResult>> sendAsync, CancellationToken cancellationToken)
        => AIHttpExecution.ExecuteAsync(Name, AICapability.Chat, model, request.RequestId, TimeProvider, async token =>
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var message = CreateHttpRequestMessage(model, messages, request, isStreaming);
            return await sendAsync(client, message, token).ConfigureAwait(false);
        }, cancellationToken);
    private HttpRequestMessage CreateHttpRequestMessage(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions request, bool isStreaming)
    {
        var target = ResolveTarget(model, RelativeChatCompletionsPath);
        var payload = new OpenAICompatibleChatCompletionRequest
        {
            Model = target.Model,
            Messages = messages.Select(message => new OpenAICompatibleChatMessage
            {
                Role = message.Role.Value,
                Content = message.Text,
            }).ToList(),
            Temperature = model.Temperature,
            TopP = model.TopP,
            MaxTokens = model.MaxOutputTokens,
            Stream = isStreaming,
            StreamOptions = isStreaming ? new OpenAICompatibleStreamOptions { IncludeUsage = true } : null,
            ResponseFormat = MapResponseFormat(request.ResponseFormat, request.Strict),
        };

        CustomizeRequest(payload, request, model);

        var requestMessage = target.CreateRequest(isStreaming ? "text/event-stream" : "application/json", _providerOptions.Headers);
        requestMessage.Content = JsonContent.Create(payload, options: SerializerOptions);
        return requestMessage;
    }

    private static OpenAICompatibleResponseFormat? MapResponseFormat(ChatResponseFormat? format, bool strict)
    {
        return format switch
        {
            null or ChatResponseFormatText => null,
            ChatResponseFormatJson { Schema: null } => new OpenAICompatibleResponseFormat
            {
                Type = "json_object",
            },
            ChatResponseFormatJson json => new OpenAICompatibleResponseFormat
            {
                Type = "json_schema",
                JsonSchema = new OpenAICompatibleJsonSchema
                {
                    Name = json.SchemaName!,
                    Strict = strict,
                    Schema = json.Schema!.Value,
                },
            },
            _ => throw new AIConfigurationException($"Unsupported chat response format '{format}'."),
        };
    }

    private async Task<ChatResponse> ParseChatCompletionResponseAsync(
        HttpResponseMessage httpResponse,
        AIResolvedModel model,
        AIChatOptions request,
        CancellationToken cancellationToken)
    {
        if (!httpResponse.IsSuccessStatusCode)
        {
            throw await CreateProviderExceptionAsync(httpResponse, model, request, cancellationToken).ConfigureAwait(false);
        }

        OpenAICompatibleChatCompletionEnvelope? envelope;
        try
        {
            envelope = await httpResponse.Content.ReadFromJsonAsync<OpenAICompatibleChatCompletionEnvelope>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException error)
        {
            // 组装请求和解析响应都可能抛出 JsonException。保留异常类型，并附上 HTTP 状态码，网关才能确认请求已经发出。
            error.Data[nameof(HttpStatusCode)] = httpResponse.StatusCode;
            throw;
        }

        var providerRequestId = GetProviderRequestId(httpResponse) ?? envelope?.Id;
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
            choice.Message?.Content ?? string.Empty, choice.FinishReason, MapUsage(envelope.Usage));
    }

    private async Task<StreamingResponse> EnsureStreamingResponseAsync(
        HttpResponseMessage httpResponse,
        AIResolvedModel model,
        AIChatOptions request,
        CancellationToken cancellationToken)
    {
        if (!httpResponse.IsSuccessStatusCode)
        {
            using (httpResponse)
            {
                await AIResponseReader.BufferAsync(httpResponse, _providerOptions, Name, AICapability.Chat,
                    model, request.RequestId, cancellationToken).ConfigureAwait(false);
                throw await CreateProviderExceptionAsync(httpResponse, model, request, cancellationToken).ConfigureAwait(false);
            }
        }

        return new StreamingResponse(httpResponse, GetProviderRequestId(httpResponse));
    }

    private async IAsyncEnumerable<ChatResponseUpdate> ParseStreamAsync(
        StreamingResponse streamingResponse,
        AIResolvedModel model,
        AIChatOptions request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var httpResponse = streamingResponse.Response;
        await using var responseStream = await httpResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(responseStream);
        var lines = new AIResponseReader.BoundedLineReader(reader, _providerOptions.MaxStreamLineCharacters);

        var sawDone = false;
        UsageDetails? usage = null;
        string? responseId = null;
        string? finishReason = null;
        var providerRequestId = streamingResponse.ProviderRequestId;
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

            var envelope = JsonSerializer.Deserialize<OpenAICompatibleChatCompletionEnvelope>(payload, SerializerOptions)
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
            usage = envelope.Usage is null ? usage : MapUsage(envelope.Usage);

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

    private OpenAICompatibleChoice? ReadChoice(OpenAICompatibleChatCompletionEnvelope envelope, AIResolvedModel model,
        AIChatOptions request, HttpStatusCode statusCode, string? providerRequestId)
    {
        var choices = envelope.Choices;
        var choice = choices is { Count: > 0 } ? choices[0] : null;
        if (envelope.Error.ValueKind == JsonValueKind.Object || choice?.Error.ValueKind == JsonValueKind.Object
            || choice?.FinishReason == "error")
        {
            // A compatible provider can report a generation failure after it has committed successful HTTP headers.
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

    private Task<AIProviderException> CreateProviderExceptionAsync(HttpResponseMessage response, AIResolvedModel model,
        AIChatOptions request, CancellationToken cancellationToken)
        => AIProviderErrors.CreateAsync(Name, response, AICapability.Chat, model, request.RequestId, cancellationToken);
    private string GetBaseAddress()
    {
        var baseAddress = string.IsNullOrWhiteSpace(_providerOptions.BaseAddress)
            ? DefaultBaseAddress
            : _providerOptions.BaseAddress;

        return baseAddress.EndsWith('/') ? baseAddress : $"{baseAddress}/";
    }

    private static UsageDetails? MapUsage(OpenAICompatibleUsage? usage)
    {
        return usage is null
            ? null
            : new UsageDetails
            {
                InputTokenCount = usage.PromptTokens,
                OutputTokenCount = usage.CompletionTokens,
                TotalTokenCount = usage.TotalTokens,
            };
    }

    private static string? GetProviderRequestId(HttpResponseMessage response)
        => AIProviderErrors.GetProviderRequestId(response);
    private sealed record StreamingResponse(HttpResponseMessage Response, string? ProviderRequestId);

    protected sealed class OpenAICompatibleChatCompletionRequest
    {
        [JsonPropertyName("model")]
        public string Model { get; init; } = string.Empty;

        [JsonPropertyName("messages")]
        public List<OpenAICompatibleChatMessage> Messages { get; init; } = [];

        [JsonPropertyName("temperature")]
        public double? Temperature
        {
            get; init;
        }

        [JsonPropertyName("top_p")]
        public double? TopP
        {
            get; init;
        }

        [JsonPropertyName("max_tokens")]
        public int? MaxTokens
        {
            get; set;
        }

        [JsonPropertyName("max_completion_tokens")]
        public int? MaxCompletionTokens
        {
            get; set;
        }

        [JsonPropertyName("stream")]
        public bool Stream
        {
            get; init;
        }

        [JsonPropertyName("stream_options")]
        public OpenAICompatibleStreamOptions? StreamOptions
        {
            get; init;
        }

        [JsonPropertyName("response_format")]
        public OpenAICompatibleResponseFormat? ResponseFormat
        {
            get; init;
        }
    }

    protected sealed class OpenAICompatibleResponseFormat
    {
        [JsonPropertyName("type")]
        public string Type { get; init; } = string.Empty;

        [JsonPropertyName("json_schema")]
        public OpenAICompatibleJsonSchema? JsonSchema
        {
            get; init;
        }
    }

    protected sealed class OpenAICompatibleJsonSchema
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;

        [JsonPropertyName("strict")]
        public bool Strict
        {
            get; init;
        }

        [JsonPropertyName("schema")]
        public JsonElement Schema
        {
            get; init;
        }
    }

    protected sealed class OpenAICompatibleChatMessage
    {
        [JsonPropertyName("role")]
        public string Role { get; init; } = string.Empty;

        [JsonPropertyName("content")]
        public string Content { get; init; } = string.Empty;
    }

    protected sealed class OpenAICompatibleStreamOptions
    {
        [JsonPropertyName("include_usage")]
        public bool IncludeUsage
        {
            get; init;
        }
    }

    private sealed class OpenAICompatibleChatCompletionEnvelope
    {
        [JsonPropertyName("error")]
        public JsonElement Error
        {
            get; init;
        }

        [JsonPropertyName("id")]
        public string? Id
        {
            get; init;
        }

        [JsonPropertyName("model")]
        public string? Model
        {
            get; init;
        }

        [JsonPropertyName("choices")]
        public List<OpenAICompatibleChoice?>? Choices { get; init; } = [];

        [JsonPropertyName("usage")]
        public OpenAICompatibleUsage? Usage
        {
            get; init;
        }
    }

    private sealed class OpenAICompatibleChoice
    {
        [JsonPropertyName("error")]
        public JsonElement Error
        {
            get; init;
        }

        [JsonPropertyName("message")]
        public OpenAICompatibleResponseMessage? Message
        {
            get; init;
        }

        [JsonPropertyName("delta")]
        public OpenAICompatibleResponseDelta? Delta
        {
            get; init;
        }

        [JsonPropertyName("finish_reason")]
        public string? FinishReason
        {
            get; init;
        }
    }

    private sealed class OpenAICompatibleResponseMessage
    {
        [JsonPropertyName("content")]
        public string? Content
        {
            get; init;
        }
    }

    private sealed class OpenAICompatibleResponseDelta
    {
        [JsonPropertyName("content")]
        public string? Content
        {
            get; init;
        }
    }

    private sealed class OpenAICompatibleUsage
    {
        [JsonPropertyName("prompt_tokens")]
        public int PromptTokens
        {
            get; init;
        }

        [JsonPropertyName("completion_tokens")]
        public int CompletionTokens
        {
            get; init;
        }

        [JsonPropertyName("total_tokens")]
        public int TotalTokens
        {
            get; init;
        }
    }

}
