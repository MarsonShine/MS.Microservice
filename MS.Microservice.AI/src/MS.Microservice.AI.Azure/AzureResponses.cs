using System.ClientModel;
using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;
using OpenAI.Responses;
using ChatCall = MS.Microservice.AI.Core.ChatCompletionsProviderBase.ChatCall;

namespace MS.Microservice.AI.Azure;

// OpenAI 2.15 的 Responses 客户端和 MEAI 适配入口仍标记为实验性。
#pragma warning disable OPENAI001
/// <summary>通过 MEAI 调用 Azure Responses，并根据 SDK 原生响应或终态事件确定结束原因和用量。</summary>
internal sealed class AzureResponses(AzureDeploymentTarget target)
{
    private readonly Uri _endpoint = target.ApiBase;
    private readonly string _deployment = target.Deployment.Deployment!;
    private readonly ApiKeyCredential _credential = new(target.Resource.ApiKey!);

    internal async Task<ChatResponse> CompleteAsync(ChatCall call, CancellationToken token)
    {
        var transport = new AzureResponsesTransport(call);
        using var http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = CreateClient(http);
        ChatResponse response;
        try
        {
            response = await client.GetResponseAsync(call.Messages, CreateOptions(call), token).ConfigureAwait(false);
        }
        catch (Exception error) when (IsInvalidPayload(call, error))
        {
            throw transport.InvalidResponse("malformed response", error);
        }

        if (response.RawRepresentation is not ResponseResult result)
        {
            throw transport.InvalidResponse("missing response");
        }

        var finish = transport.Finish(result);
        // MEAI 在多条消息间插入换行，会改变结构化输出。SDK 按内容顺序直接拼接。
        var answer = ChatResult.Response(call.ProviderName, result.Model ?? call.Model.Model, transport.ProviderRequestId,
            result.Id, result.GetOutputText(), finish, response.Usage);
        answer.RawRepresentation = result;
        return answer;
    }

    internal async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(ChatCall call,
        [EnumeratorCancellation] CancellationToken token)
    {
        var transport = new AzureResponsesTransport(call);
        using var http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = CreateClient(http);
        var stream = client.GetStreamingResponseAsync(call.Messages, CreateOptions(call), token);
        await using var reader = stream.GetAsyncEnumerator();
        var model = call.Model.Model;
        var emitted = false;
        while (true)
        {
            try
            {
                if (!await reader.MoveNextAsync().ConfigureAwait(false))
                {
                    throw transport.InvalidResponse("stream ended before a terminal event");
                }
            }
            catch (Exception error) when (IsInvalidPayload(call, error))
            {
                throw transport.InvalidResponse("malformed event", error);
            }

            var update = reader.Current;
            ResponseResult result;
            switch (update.RawRepresentation)
            {
                case StreamingResponseCreatedUpdate created:
                    model = created.Response.Model ?? model;
                    continue;
                case StreamingResponseOutputTextDeltaUpdate delta:
                    if (string.IsNullOrEmpty(delta.Delta))
                    {
                        continue;
                    }
                    emitted = true;
                    update.Role = ChatRole.Assistant;
                    update.ModelId = model;
                    update.ResponseId = transport.ResponseId;
                    update.AdditionalProperties = ChatResult.Metadata(call.ProviderName, transport.ProviderRequestId);
                    yield return update;
                    continue;
                case StreamingResponseRefusalDeltaUpdate or StreamingResponseRefusalDoneUpdate:
                    throw transport.Failure("content_filter");
                case StreamingResponseFailedUpdate failed:
                    throw transport.Failure(failed.Response.Error?.Code.ToString());
                case StreamingResponseErrorUpdate error:
                    throw transport.Failure(error.Code);
                case StreamingResponseCompletedUpdate completed:
                    result = completed.Response;
                    break;
                case StreamingResponseIncompleteUpdate incomplete:
                    result = incomplete.Response;
                    break;
                default:
                    continue;
            }

            var finish = transport.Finish(result);
            model = result.Model ?? model;
            // 终态可能携带完整答案。仅在未交付过文本增量时使用它，避免将已输出的内容重复拼接。
            if (!emitted && result.GetOutputText() is { Length: > 0 } text)
            {
                yield return ChatResult.Update(call.ProviderName, model, transport.ProviderRequestId, transport.ResponseId, text);
            }

            // MEAI 未将 incomplete 的结束原因和用量映射到通用更新。
            var usage = result.Usage;
            var last = ChatResult.Update(call.ProviderName, model, transport.ProviderRequestId, transport.ResponseId,
                finish: finish, usage: usage is null ? null : new UsageDetails
                {
                    InputTokenCount = usage.InputTokenCount,
                    OutputTokenCount = usage.OutputTokenCount,
                    TotalTokenCount = usage.TotalTokenCount
                });
            last.RawRepresentation = update.RawRepresentation;
            yield return last;
            yield break;
        }
    }

    private static bool IsInvalidPayload(ChatCall call, Exception error)
        => call.Response is not null && error is (JsonException or FormatException or ArgumentOutOfRangeException or InvalidOperationException);

    private IChatClient CreateClient(HttpClient http)
    {
        var policy = ApiKeyAuthenticationPolicy.CreateHeaderApiKeyPolicy(_credential, "api-key");
        var client = new ResponsesClient(policy, new ResponsesClientOptions
        {
            Endpoint = _endpoint,
            NetworkTimeout = Timeout.InfiniteTimeSpan,
            RetryPolicy = new ClientRetryPolicy(0),
            Transport = new HttpClientPipelineTransport(http)
        });
        return client.AsIChatClient(_deployment);
    }

    private static ChatOptions CreateOptions(ChatCall call)
    {
        var options = new CreateResponseOptions { StoredOutputEnabled = false };
        if (call.Request.ResponseFormat is ChatResponseFormatJson { Schema: { } schema } json)
        {
            options.TextOptions = new ResponseTextOptions
            {
                TextFormat = ResponseTextFormat.CreateJsonSchemaFormat(json.SchemaName!,
                    BinaryData.FromString(schema.GetRawText()), null, call.Request.Strict)
            };
        }
#pragma warning disable SCME0001
        return OpenAIChatOptions.Create(call, options, ref options.Patch);
#pragma warning restore SCME0001
    }
}
#pragma warning restore OPENAI001
