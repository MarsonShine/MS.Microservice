using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Tests;

namespace MS.Microservice.AI.Qwen.Tests;

public sealed class QwenChatProviderTests() : ChatProtocolTestsBase("Qwen", "max_tokens")
{
    protected override void RegisterProvider(IServiceCollection services, Dictionary<string, string?> settings, bool custom)
    {
        settings["AI:Providers:Qwen:ApiKey"] = "qwen-key";
        if (custom)
        {
            settings["AI:Providers:Qwen:BaseAddress"] = "https://offline.invalid/proxy/v2";
        }
        services.AddMicroserviceAI(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).AddQwen();
    }

    protected override void AssertTarget(Sent call, bool custom)
    {
        Assert.Equal(custom ? "https://offline.invalid/proxy/v2/chat/completions" : "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", call.Url);
        Assert.Equal("Bearer qwen-key", call.Authorization);
        Assert.Null(call.ApiKey);
    }

    [Fact]
    public async Task C01_C02_C06_JsonAnswerKeepsTheDashScopeRequestIdAndExcludesReasoning()
    {
        const string body = """
            {"id":"qwen-1","model":"qwen-plus",
             "choices":[{"message":{"role":"assistant","reasoning_content":"internal","content":"{}"},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":4,"completion_tokens":2,"total_tokens":6}}
            """;
        var transport = new Transport(_ =>
        {
            var response = Json(200, body);
            response.Headers.Add("x-dashscope-request-id", "dashscope-id");
            return response;
        })
        {
            RequestId = null
        };
        using var host = Host(transport);

        var reply = await Complete(host, new ChatOptions { ResponseFormat = ChatResponseFormat.Json });

        var call = Assert.Single(transport.Calls);
        AssertTarget(call, custom: false);
        var expected = ExpectedBody("default-model");
        expected["response_format"] = new
        {
            type = "json_object"
        };
        AssertBody(call.Body, expected);
        Assert.Equal(Provider, reply.AdditionalProperties![AIChatMetadata.Provider]);
        Assert.Equal("dashscope-id", reply.AdditionalProperties[AIChatMetadata.ProviderRequestId]);
        Assert.Equal(("qwen-1", "qwen-plus", "{}"), (reply.ResponseId, reply.ModelId, reply.Text));
        Assert.Equal((4L, 2L, 6L), (reply.Usage!.InputTokenCount, reply.Usage.OutputTokenCount, reply.Usage.TotalTokenCount));
    }

    [Fact]
    public async Task S01_T05_TrailingUsageCountsReasoningTokensOnlyOnce()
    {
        const string body = """
            data: {"id":"qwen-2","model":"qwen-plus","choices":[{"delta":{"reasoning_content":"internal","content":""},"finish_reason":null}],"usage":null}

            data: {"id":"qwen-2","model":"qwen-plus","choices":[{"delta":{"content":"千问"},"finish_reason":null}]}

            data: {"id":"qwen-2","model":"qwen-plus","choices":[{"delta":{"content":"流式"},"finish_reason":"stop"}]}

            data: {"id":"qwen-2","model":"qwen-plus","choices":[],"usage":{"prompt_tokens":8,"completion_tokens":3,"completion_tokens_details":{"reasoning_tokens":1},"total_tokens":11}}

            data: [DONE]
            """;
        var transport = new Transport(_ => Sse(body));
        var reporter = new FailingReporter();
        using var host = Host(transport, reporter: reporter);
        var chunks = new List<ChatResponseUpdate>();

        await ReadStream(host, chunks);

        Assert.Equal("千问流式", string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(ChatFinishReason.Stop, Assert.Single(chunks, c => c.FinishReason.HasValue).FinishReason);
        var usage = Assert.Single(chunks.SelectMany(c => c.Contents).OfType<UsageContent>()).Details;
        Assert.Equal((8L, 3L, 11L), (usage.InputTokenCount, usage.OutputTokenCount, usage.TotalTokenCount));
        Assert.Equal(11, Assert.Single(reporter.Records).TotalTokens);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData("""{"error":{"code":"data_inspection_failed","message":"Input rejected"}}""", null)]
    [InlineData("""{"error":{"code":"data_inspection_failed"}}""", null)]
    [InlineData("""{"code":"DataInspectionFailed","message":"Input rejected","request_id":"dashscope-id"}""", "dashscope-id")]
    public async Task C08_ContentInspectionFailureStopsTheCall(string body, string? requestId)
    {
        var transport = new Transport(_ => Json(400, body)) { RequestId = null };
        using var host = Host(transport, retries: 2);

        var error = await Assert.ThrowsAsync<AIContentSafetyException>(() => Complete(host));

        Assert.Equal((Provider, AIErrorCodes.ContentFiltered, 400, false),
            (error.Provider, error.ErrorCode, error.StatusCode, error.IsTransient));
        Assert.Equal(requestId, error.ProviderRequestId);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task T04_ChatAndSpeechShareTheSlotUntilTheStreamIsDisposed()
    {
        var transport = new Transport(n => n == 1 ? Sse(Delta + "\n\n") : new TrackedResponse(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1]) { Headers = { ContentType = new("audio/mpeg") } }
        });
        using var host = Host(transport);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var chat = host.GetRequiredService<IChatClient>();
        var tts = host.GetRequiredService<IAITtsClient>();
        var options = new AIChatOptions { Provider = "qWeN", ModelId = "qwen-plus" };
        var speech = new AITtsRequest { Input = "hello", Provider = Provider, Model = "speech", Voice = "alloy" };
        Task<AITtsResponse> next;
        await using (var stream = chat.GetStreamingResponseAsync(Messages, options, deadline.Token).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync());
            Assert.Equal("好", stream.Current.Text);
            var waiting = tts.SynthesizeAsync(speech, cancel.Token).AsTask();
            Assert.False(waiting.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

            next = tts.SynthesizeAsync(speech, deadline.Token).AsTask();
            Assert.False(next.IsCompleted);
            Assert.Single(transport.Calls);
        }

        Assert.Equal(Provider, (await next).Provider);
        Assert.Equal(2, transport.Calls.Count);
        var call = transport.Calls[1];
        Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1/audio/speech", call.Url);
        Assert.Equal("Bearer qwen-key", call.Authorization);
        Assert.Equal("speech", JsonSerializer.Deserialize<JsonElement>(call.Body).GetProperty("model").GetString());
        Assert.True(transport.Disposed);
    }
}
