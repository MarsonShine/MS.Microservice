using System.ClientModel;
using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using ChatClient = global::OpenAI.Chat.ChatClient;
using ChatCompletionOptions = global::OpenAI.Chat.ChatCompletionOptions;
using OpenAIClientOptions = global::OpenAI.OpenAIClientOptions;
using OpenAIResponseFormat = global::OpenAI.Chat.ChatResponseFormat;

namespace MS.Microservice.AI.OpenAI;

internal sealed class OpenAIChatProvider : ChatCompletionsProviderBase
{
    public OpenAIChatProvider(
        IHttpClientFactory httpClientFactory,
        IOptions<AIOptions> options,
        AIProviderConcurrency concurrency,
        TimeProvider timeProvider,
        ILogger<OpenAIChatProvider> logger)
        : base(httpClientFactory, options, concurrency, timeProvider, logger)
    {
    }

    public override string Name => OpenAIProviderDefaults.ProviderName;

    protected override string HttpClientName => OpenAIProviderDefaults.HttpClientName;

    protected override string DefaultBaseAddress => OpenAIProviderDefaults.DefaultBaseAddress;

    protected override async Task<ChatResponse> CompleteAsync(ChatCall call, IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken)
    {
        var transport = new OpenAIChatTransport(call, ProviderOptions);
        using var http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = CreateClient(call, http);
        var response = await client.GetResponseAsync(messages, CreateOptions(call, messages), cancellationToken).ConfigureAwait(false);
        if (response.FinishReason == ChatFinishReason.ContentFilter ||
            response.RawRepresentation is global::OpenAI.Chat.ChatCompletion { Refusal.Length: > 0 })
        {
            throw Refusal(call, transport.ProviderRequestId);
        }

        response.ModelId ??= call.Model.Model;
        response.Messages[0].Role = ChatRole.Assistant;
        if (!transport.HasFinishReason)
        {
            response.FinishReason = null;
        }
        response.AdditionalProperties = ChatResult.Metadata(Name, transport.ProviderRequestId);
        return response;
    }

    protected override async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(ChatCall call, IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var transport = new OpenAIChatTransport(call, ProviderOptions);
        using var http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = CreateClient(call, http);
        var model = call.Model.Model;
        ChatFinishReason? finish = null;
        UsageDetails? usage = null;
        var stream = client.GetStreamingResponseAsync(messages, CreateOptions(call, messages), cancellationToken);
        await foreach (var update in stream.ConfigureAwait(false))
        {
            // MEAI 在流结束后才汇总拒答。先检查 SDK 增量，防止同一帧的文字进入业务处理。
            if (update.FinishReason == ChatFinishReason.ContentFilter ||
                update.RawRepresentation is global::OpenAI.Chat.StreamingChatCompletionUpdate { RefusalUpdate.Length: > 0 })
            {
                throw Refusal(call, transport.ProviderRequestId);
            }

            model = update.ModelId ?? model;
            // MEAI 可能将上一帧的结束原因带到用量帧。读完尾部错误和用量后再确认一次完成。
            finish ??= update.FinishReason;
            update.FinishReason = null;
            if (update.Contents.OfType<UsageContent>().FirstOrDefault() is { } counts)
            {
                if (usage is not null && (usage.InputTokenCount, usage.OutputTokenCount, usage.TotalTokenCount) !=
                    (counts.Details.InputTokenCount, counts.Details.OutputTokenCount, counts.Details.TotalTokenCount))
                {
                    throw transport.InvalidResponse("conflicting token counts");
                }
                usage = counts.Details;
                update.Contents.Remove(counts);
            }
            if (update.Contents.Count == 0)
            {
                continue;
            }
            update.Role ??= ChatRole.Assistant;
            update.ModelId = model;
            update.ResponseId ??= transport.ResponseId;
            update.AdditionalProperties = ChatResult.Metadata(Name, transport.ProviderRequestId);
            yield return update;
        }

        if (finish is null && !transport.SawDone)
        {
            throw transport.InvalidResponse("stream ended before a completion marker");
        }

        yield return ChatResult.Update(Name, model, transport.ProviderRequestId, transport.ResponseId,
            finish: finish?.Value ?? "stop", usage: usage);
    }

    private AIContentSafetyException Refusal(ChatCall call, string? providerRequestId)
        => new("OpenAI refused the chat request.", provider: Name, model: call.Model.Model,
            scenario: call.Model.Scenario, requestId: call.Request.RequestId,
            providerRequestId: providerRequestId, statusCode: (int)call.Response!.StatusCode);

    private IChatClient CreateClient(ChatCall call, HttpClient http)
        => new ChatClient(call.Model.Model, new ApiKeyCredential(ProviderOptions.ApiKey!), new OpenAIClientOptions
        {
            Endpoint = new Uri(GetBaseAddress()),
            // SDK 的默认网络时限会覆盖多次尝试和流式读取。超时和重试由共享执行层控制。
            NetworkTimeout = Timeout.InfiniteTimeSpan,
            RetryPolicy = new ClientRetryPolicy(0),
            Transport = new HttpClientPipelineTransport(http)
        }).AsIChatClient();

    private static ChatOptions CreateOptions(ChatCall call, IReadOnlyList<ChatMessage> messages)
    {
        if (messages.Any(message => message.Role != ChatRole.System && message.Role != ChatRole.User &&
            message.Role != ChatRole.Assistant && message.Role.Value != "developer"))
        {
            throw new AIConfigurationException("OpenAI chat only supports system, developer, user and assistant text messages.");
        }

        var model = call.Model;
        return new ChatOptions
        {
            Temperature = (float?)model.Temperature,
            TopP = (float?)model.TopP,
            MaxOutputTokens = model.MaxOutputTokens,
            // 当端点拒绝 response_format 时，降级到文本必须完全省略该字段。
            ResponseFormat = call.Request.ResponseFormat is ChatResponseFormatText ? null : call.Request.ResponseFormat,
            RawRepresentationFactory = _ => CreateNativeOptions(call)
        };
    }

    private static ChatCompletionOptions CreateNativeOptions(ChatCall call)
    {
        var options = new ChatCompletionOptions();
        // MEAI 会按严格模式改写 Schema。将调用方已校验的原始约束交给 SDK，保留可选字段和 strict 的取值。
        if (call.Request.ResponseFormat is ChatResponseFormatJson { Schema: { } schema } json)
        {
            options.ResponseFormat = OpenAIResponseFormat.CreateJsonSchemaFormat(json.SchemaName!,
                BinaryData.FromString(schema.GetRawText()), jsonSchemaIsStrict: call.Request.Strict);
        }

        // SDK 采样属性只接受 float。配置中的 double 可能在转换时越过边界，例如 1.99999999 会变为 2。
#pragma warning disable SCME0001
        if (call.Model.Temperature is { } temperature && (float)temperature != temperature)
        {
            options.Patch.Set("$.temperature"u8, temperature);
        }
        if (call.Model.TopP is { } topP && (float)topP != topP)
        {
            options.Patch.Set("$.top_p"u8, topP);
        }
#pragma warning restore SCME0001
        return options;
    }
}
