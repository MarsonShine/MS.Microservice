using Microsoft.Extensions.AI;
using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.Threading;

namespace MS.Microservice.AI.Core;

/// <summary>为 Chat Completions 和 Azure Responses 管理一次聊天调用的并发名额、计时和响应释放。</summary>
/// <remarks>派生类选择协议和部署。协议适配器通过 <see cref="ChatCall"/> 发送请求，
/// 重试范围止于该对象返回 HTTP 响应。此后解析失败或流中断都不会重发请求。</remarks>
internal abstract partial class ChatCompletionsProviderBase
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _concurrencyGate;

    protected ChatCompletionsProviderBase(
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

        ProviderOptions = providerOptions;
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

    protected TimeProvider TimeProvider
    {
        get;
    }

    protected AIProviderRegistrationOptions ProviderOptions
    {
        get;
    }

    protected async ValueTask<ChatResponse> ExecuteAsync(
        AIResolvedModel model, IReadOnlyList<ChatMessage> messages, AIChatOptions request,
        Func<ChatCall, CancellationToken, Task<ChatResponse>> complete, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(request);

        using var lease = await _concurrencyGate.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var startedAt = TimeProvider.GetTimestamp();
        using var activity = StartActivity(model, request, isStreaming: false);
        var call = new ChatCall(this, model, messages, request, isStreaming: false);
        var succeeded = false;
        try
        {
            var response = await complete(call, cancellationToken).ConfigureAwait(false);
            succeeded = true;
            activity?.SetStatus(ActivityStatusCode.Ok);
            return response;
        }
        catch (Exception exception)
        {
            // 网关依靠状态码区分响应解析失败与发送前的序列化失败。
            if (exception is JsonException && call.Response is { } response)
            {
                exception.Data[nameof(HttpStatusCode)] = response.StatusCode;
            }
            activity?.SetStatus(ActivityStatusCode.Error, exception.GetType().Name);
            _logger.LogWarning("AI provider {Provider} chat request failed for model {Model}: {FailureType}.", Name, model.Model, exception.GetType().Name);
            throw;
        }
        finally
        {
            if (call.Response is { } response)
            {
                DisposeResponse(response, preserveFailure: !succeeded);
            }
            ChatCompleted(_logger, Name, TimeProvider.GetElapsedTime(startedAt).TotalMilliseconds, model.Model);
        }
    }

    protected async IAsyncEnumerable<ChatResponseUpdate> ExecuteStreamingAsync(
        AIResolvedModel model, IReadOnlyList<ChatMessage> messages, AIChatOptions request,
        Func<ChatCall, CancellationToken, IAsyncEnumerable<ChatResponseUpdate>> stream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(request);
        using var lease = await _concurrencyGate.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var startedAt = TimeProvider.GetTimestamp();
        using var activity = StartActivity(model, request, isStreaming: true);
        // 排队结束后才开始计时。这个时限覆盖握手、重试等待和后续读流，收到首段文本也不会重新计时。
        using var timeout = new CancellationTokenSource(model.Timeout, TimeProvider);
        using var streamCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var call = new ChatCall(this, model, messages, request, isStreaming: true);
        var readFailed = false;
        try
        {
            await using var parser = stream(call, streamCancellation.Token).GetAsyncEnumerator();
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
            if (readFailed)
            {
                activity?.SetStatus(ActivityStatusCode.Error);
            }
            if (call.Response is { } response)
            {
                // 读取失败时保留原异常。正常读完或调用方提前退出时，释放失败仍须告知调用方。
                DisposeResponse(response, preserveFailure: readFailed);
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
        Message = "AI provider {Provider} chat call ended in {ElapsedMilliseconds}ms for model {Model}.")]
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

    protected Uri GetBaseAddress(string defaultBaseAddress)
    {
        var baseAddress = string.IsNullOrWhiteSpace(ProviderOptions.BaseAddress)
            ? defaultBaseAddress
            : ProviderOptions.BaseAddress;

        return new Uri(baseAddress.EndsWith('/') ? baseAddress : $"{baseAddress}/");
    }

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

    // 一次逻辑调用只持有最后的成功响应。握手失败时先释放当次响应，再由 AIHttpExecution 决定是否重试。
    internal sealed class ChatCall(ChatCompletionsProviderBase provider, AIResolvedModel model,
        IReadOnlyList<ChatMessage> messages, AIChatOptions request, bool isStreaming)
    {
        public string ProviderName => provider.Name;
        public AIProviderRegistrationOptions ProviderOptions => provider.ProviderOptions;
        public AIResolvedModel Model { get; } = model;
        public IReadOnlyList<ChatMessage> Messages { get; } = messages;
        public AIChatOptions Request { get; } = request;
        public bool IsStreaming { get; } = isStreaming;
        public HttpResponseMessage? Response
        {
            get; private set;
        }

        /// <summary>为每次尝试重新创建请求，检查 HTTP 状态并返回成功响应。</summary>
        /// <remarks>成功的流式响应只读到响应头，后续由协议适配器边读边检查。原始响应由外层调用统一释放。</remarks>
        public Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> createRequest, CancellationToken cancellationToken)
            => AIHttpExecution.ExecuteAsync(provider.Name, AICapability.Chat, Model, Request.RequestId, provider.TimeProvider,
                async token =>
                {
                    var client = provider._httpClientFactory.CreateClient(provider.HttpClientName);
                    using var message = createRequest();
                    var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    try
                    {
                        if (!IsStreaming || !response.IsSuccessStatusCode)
                        {
                            await AIResponseReader.BufferAsync(response, provider.ProviderOptions, provider.Name,
                                AICapability.Chat, Model, Request.RequestId, token).ConfigureAwait(false);
                        }
                        if (!response.IsSuccessStatusCode)
                        {
                            throw await AIProviderErrors.CreateAsync(provider.Name, response, AICapability.Chat, Model,
                                Request.RequestId, token).ConfigureAwait(false);
                        }

                        Response = response;
                        return response;
                    }
                    catch
                    {
                        provider.DisposeResponse(response, preserveFailure: true);
                        throw;
                    }
                }, cancellationToken);
    }
}
