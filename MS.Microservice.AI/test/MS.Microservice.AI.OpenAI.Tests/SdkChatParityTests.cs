using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using Xunit;
using ChatClient = global::OpenAI.Chat.ChatClient;
using OpenAIClientOptions = global::OpenAI.OpenAIClientOptions;

namespace MS.Microservice.AI.OpenAI.Tests;

// 对照裸 SDK、MEAI 和生产入口。升级后若差异消失，复核对应扩展能否删除。
public sealed partial class ChatProtocolTests
{
    [Fact]
    public async Task ProductionCallsUseSdkResponsesForBothOperations()
    {
        var transport = new Transport(index => index == 1 ? Json(200, Success) : Sse(StreamBody));
        using var host = Host(transport);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
        var reply = await Complete(host, new ChatOptions { MaxOutputTokens = 128 });
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks);

        Assert.IsType<global::OpenAI.Chat.ChatCompletion>(reply.RawRepresentation);
        Assert.IsType<global::OpenAI.Chat.StreamingChatCompletionUpdate>(chunks.Single(c => c.Text == "好").RawRepresentation);
        Assert.Equal(2, transport.Calls.Count);
        var request = JsonSerializer.Deserialize<JsonElement>(transport.Calls[0].Body);
        Assert.Equal(128, request.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(request.TryGetProperty("max_tokens", out _));
        Assert.True(transport.Disposed);
    }

    private static ChatClient SdkClient(HttpClient http)
    {
        http.DefaultRequestHeaders.Add("X-Route", "test");
        return new ChatClient("default-model", new ApiKeyCredential("offline"), new OpenAIClientOptions
        {
            Endpoint = new Uri("https://offline.invalid/proxy/v2/"),
            RetryPolicy = new ClientRetryPolicy(0),
            Transport = new HttpClientPipelineTransport(http)
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SdkParity_C03_C05_BothClientsHonorSchemaAndOutputLimit(bool strict)
    {
        var transport = new Transport();
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        using var sdk = SdkClient(http).AsIChatClient();
        var format = ChatResponseFormat.ForJsonSchema(JsonSerializer.Deserialize<JsonElement>(Schema), "answer");

        var local = await Complete(host, new AIChatOptions { ResponseFormat = format, Strict = strict, MaxOutputTokens = 128 });
        var adapted = await sdk.GetResponseAsync(Messages, new ChatOptions
        {
            ResponseFormat = format,
            AdditionalProperties = new() { ["strict"] = strict },
            MaxOutputTokens = 128
        });

        Assert.Equal((local.Text, local.ModelId, local.ResponseId, local.FinishReason, local.Usage?.TotalTokenCount),
            (adapted.Text, adapted.ModelId, adapted.ResponseId, adapted.FinishReason, adapted.Usage?.TotalTokenCount));
        Assert.Equal(2, transport.Calls.Count);
        var expected = ExpectedBody("default-model");
        expected["max_tokens"] = 128;
        expected["response_format"] = new
        {
            type = "json_schema",
            json_schema = new
            {
                name = "answer",
                strict,
                schema = JsonSerializer.Deserialize<JsonElement>(Schema)
            }
        };
        Assert.All(transport.Calls, call => AssertBody(call.Body, expected));
    }

    [Fact]
    public async Task SdkParity_C07_EmbeddedErrorCanLookLikeAValidReply()
    {
        const string body = """{"error":{"message":"failed"},"choices":[{"message":{"role":"assistant","content":"partial"},"finish_reason":"stop"}]}""";
        var transport = new Transport(_ => Json(200, body));
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        using var sdk = SdkClient(http).AsIChatClient();

        var error = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(AIErrorCodes.ProviderUnavailable, error.ErrorCode);
        var adapted = await sdk.GetResponseAsync(Messages);
        Assert.Equal("partial", adapted.Text);
        Assert.Equal(2, transport.Calls.Count);
    }

    [Fact]
    public async Task SdkParity_S01_NativeAndAdaptedClientsPreserveTextFinishAndTrailingUsage()
    {
        var transport = new Transport(_ => Sse(StreamBody));
        using var http = new HttpClient(transport);
        var client = SdkClient(http);
        var updates = await client.CompleteChatStreamingAsync("题").ToListAsync();
        Assert.Equal("好", string.Concat(updates.SelectMany(u => u.ContentUpdate).Select(p => p.Text)));
        Assert.Equal(global::OpenAI.Chat.ChatFinishReason.Stop, Assert.Single(updates, u => u.FinishReason.HasValue).FinishReason);
        Assert.Equal(3, Assert.Single(updates, u => u.Usage is not null).Usage.TotalTokenCount);

        using var adapted = client.AsIChatClient();
        AssertCompleted(await adapted.GetStreamingResponseAsync(Messages).ToListAsync());
        Assert.Equal(2, transport.Calls.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData(Delta + "\n\n")]
    public async Task SdkParity_S02_S03_DoneAndTruncationProduceTheSameSdkUpdates(string prefix)
    {
        var transport = new Transport(n => Sse(n % 2 == 1 ? prefix + Done + "\n\n" : prefix));
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        var raw = SdkClient(http);
        using var sdk = raw.AsIChatClient();

        var completed = new List<ChatResponseUpdate>();
        await ReadStream(host, completed);
        Assert.Equal(ChatFinishReason.Stop, completed[^1].FinishReason);
        var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, []));
        Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);

        var normal = await sdk.GetStreamingResponseAsync(Messages).ToListAsync();
        var truncated = await sdk.GetStreamingResponseAsync(Messages).ToListAsync();
        Assert.Equal(prefix.Length == 0 ? 0 : 1, normal.Count);
        Assert.Equal(normal.Select(u => (u.Text, u.FinishReason)), truncated.Select(u => (u.Text, u.FinishReason)));
        Assert.All(normal, u => Assert.Null(u.FinishReason));

        var rawNormal = await raw.CompleteChatStreamingAsync("题").ToListAsync();
        var rawTruncated = await raw.CompleteChatStreamingAsync("题").ToListAsync();
        Assert.Equal(normal.Count, rawNormal.Count);
        Assert.Equal(rawNormal.Count, rawTruncated.Count);
        Assert.Equal(rawNormal.SelectMany(u => u.ContentUpdate).Select(p => p.Text),
            rawTruncated.SelectMany(u => u.ContentUpdate).Select(p => p.Text));
        Assert.All(rawNormal.Concat(rawTruncated), update => Assert.Null(update.FinishReason));
        Assert.Equal(6, transport.Calls.Count);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task SdkParity_T01_DisablingSdkRetriesLeavesOneSend(int status)
    {
        var transport = new Transport(_ => Json(status, """{"error":{"message":"busy"}}"""));
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        using var sdk = SdkClient(http).AsIChatClient();

        var error = await Assert.ThrowsAnyAsync<ClientResultException>(() => sdk.GetResponseAsync(Messages));

        Assert.Equal(status, error.Status);
        Assert.Single(transport.Calls);
    }
}
