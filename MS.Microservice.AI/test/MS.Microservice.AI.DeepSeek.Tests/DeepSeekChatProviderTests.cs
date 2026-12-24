using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Tests;

namespace MS.Microservice.AI.DeepSeek.Tests;

public sealed class DeepSeekChatProviderTests() : ChatProtocolTestsBase("DeepSeek", "max_tokens")
{
    protected override void RegisterProvider(IServiceCollection services, Dictionary<string, string?> settings, bool custom)
    {
        settings["AI:Providers:DeepSeek:ApiKey"] = "deepseek-key";
        if (custom)
        {
            settings["AI:Providers:DeepSeek:BaseAddress"] = "https://offline.invalid/proxy/v2";
        }
        services.AddMicroserviceAI(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).AddDeepSeek();
    }

    protected override void AssertTarget(Sent call, bool custom)
    {
        Assert.Equal(custom ? "https://offline.invalid/proxy/v2/chat/completions" : "https://api.deepseek.com/chat/completions", call.Url);
        Assert.Equal("Bearer deepseek-key", call.Authorization);
        Assert.Null(call.ApiKey);
    }

    [Fact]
    public async Task C01_C02_C06_JsonReplyUsesOnlyTheAnswerAndKeepsTotalUsage()
    {
        const string json = """
            {"id":"deepseek-1","model":"deepseek-v4-pro",
             "choices":[{"message":{"role":"assistant","reasoning_content":"internal","content":"{}"},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":6,"completion_tokens":5,"total_tokens":11,"completion_tokens_details":{"reasoning_tokens":3}}}
            """;
        var transport = new Transport(_ => Json(200, json));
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
        Assert.Equal(("deepseek-v4-pro", "{}"), (reply.ModelId, reply.Text));
        Assert.Equal((6L, 5L, 11L), (reply.Usage!.InputTokenCount, reply.Usage.OutputTokenCount, reply.Usage.TotalTokenCount));
    }

    [Fact]
    public async Task S01_S02_ReasoningAndHeartbeatStayOutOfAnAnswerCompletedOnlyByDone()
    {
        const string body = """
            : keep-alive

            data: {"id":"deepseek-2","choices":[{"delta":{"reasoning_content":"internal","content":null},"finish_reason":null}]}

            data: {"id":"deepseek-2","choices":[{"delta":{"content":"deep "},"finish_reason":null}]}

            data: {"id":"deepseek-2","choices":[{"delta":{"content":"stream"},"finish_reason":null}]}

            data: [DONE]
            """;
        var transport = new Transport(_ => Sse(body));
        using var host = Host(transport);
        var chunks = new List<ChatResponseUpdate>();

        await ReadStream(host, chunks);

        Assert.Equal("deep stream", string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(ChatFinishReason.Stop, Assert.Single(chunks, c => c.FinishReason.HasValue).FinishReason);
        Assert.Empty(chunks.SelectMany(c => c.Contents).OfType<UsageContent>());
        Assert.Single(transport.Calls);
    }

    [Theory]
    [InlineData("insufficient_system_resource", false)]
    [InlineData("insufficient_system_resource", true)]
    [InlineData("aborted", false)]
    [InlineData("aborted", true)]
    public async Task C07_S04_InterruptedGenerationDoesNotCompleteOrReplay(string reason, bool streaming)
    {
        var json = $$"""{"choices":[{"message":{"content":"partial"},"finish_reason":"{{reason}}"}]}""";
        var transport = new Transport(_ => streaming
            ? Sse(Delta + "\n\ndata: " + json.Replace("message", "delta") + "\n\n" + Done)
            : Json(200, json));
        using var host = Host(transport, retries: 2);
        var chunks = new List<ChatResponseUpdate>();

        var error = await Assert.ThrowsAsync<AIProviderException>(() => streaming ? ReadStream(host, chunks) : Complete(host));

        Assert.Equal(Provider, error.Provider);
        Assert.Equal((AIErrorCodes.ProviderUnavailable, 200, "req-7", false),
            (error.ErrorCode, error.StatusCode, error.ProviderRequestId, error.IsTransient));
        Assert.Equal(streaming ? "好" : "", string.Concat(chunks.Select(c => c.Text)));
        Assert.DoesNotContain(chunks, c => c.FinishReason.HasValue);
        Assert.DoesNotContain("partial", error.ToString());
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task T04_ChatOnlyRegistrationRejectsSpeechBeforeSending()
    {
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport);
        var request = new AITtsRequest { Input = "hello", Provider = Provider, Model = "audio", Voice = "alloy" };

        var error = await Assert.ThrowsAsync<AIUnsupportedCapabilityException>(() =>
            host.GetRequiredService<IAITtsClient>().SynthesizeAsync(request).AsTask());

        Assert.Equal(Provider, error.Provider);
        Assert.Equal(AICapability.Tts, error.Capability);
        Assert.Empty(transport.Calls);
    }
}
