using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using Xunit;
using ChatClient = global::OpenAI.Chat.ChatClient;
using OpenAIClientOptions = global::OpenAI.OpenAIClientOptions;

namespace MS.Microservice.AI.OpenAI.Tests;

// 这里记录锁定版本的 SDK 与生产协议的差异。升级后若差异消失，应重跑 P2 并重新评估替换条件。
public sealed partial class ChatProtocolTests
{
    private static IChatClient SdkClient(HttpClient http)
    {
        http.DefaultRequestHeaders.Add("X-Route", "test");
        return new ChatClient("default-model", new ApiKeyCredential("offline"), new OpenAIClientOptions
        {
            Endpoint = new Uri("https://offline.invalid/proxy/v2/"),
            RetryPolicy = new ClientRetryPolicy(0),
            Transport = new HttpClientPipelineTransport(http)
        }).AsIChatClient();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SdkParity_C03_C05_SchemaMatchesButTokenFieldAndStreamFlagDiffer(bool strict)
    {
        var transport = new Transport();
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        using var sdk = SdkClient(http);
        var format = ChatResponseFormat.ForJsonSchema(JsonSerializer.Deserialize<JsonElement>(Schema), "answer");

        var local = await Complete(host, new AIChatOptions { ResponseFormat = format, Strict = strict, MaxOutputTokens = 128 });
        var native = await sdk.GetResponseAsync(Messages, new ChatOptions
        {
            ResponseFormat = format,
            AdditionalProperties = new() { ["strict"] = strict },
            MaxOutputTokens = 128
        });

        Assert.Equal((local.Text, local.ModelId, local.ResponseId, local.FinishReason, local.Usage?.TotalTokenCount),
            (native.Text, native.ModelId, native.ResponseId, native.FinishReason, native.Usage?.TotalTokenCount));
        Assert.Equal(2, transport.Calls.Count);
        var first = transport.Calls[0];
        var second = transport.Calls[1];
        Assert.Equal(first with
        {
            Body = second.Body
        }, second);
        var expected = JsonNode.Parse(first.Body)!.AsObject();
        var actual = JsonNode.Parse(second.Body)!.AsObject();
        Assert.False(expected["stream"]!.GetValue<bool>());
        Assert.True(expected.Remove("stream"));
        Assert.True(expected.Remove("max_tokens", out var limit));
        expected["max_completion_tokens"] = limit;
        Assert.True(JsonNode.DeepEquals(expected, actual));
    }

    [Fact]
    public async Task SdkParity_C07_EmbeddedErrorCanLookLikeAValidReply()
    {
        const string body = """{"error":{"message":"failed"},"choices":[{"message":{"role":"assistant","content":"partial"},"finish_reason":"stop"}]}""";
        var transport = new Transport(_ => Json(200, body));
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        using var sdk = SdkClient(http);

        var error = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(AIErrorCodes.ProviderUnavailable, error.ErrorCode);
        var native = await sdk.GetResponseAsync(Messages);
        Assert.Equal("partial", native.Text);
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
        using var sdk = SdkClient(http);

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
        Assert.Equal(4, transport.Calls.Count);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task SdkParity_T01_DisablingSdkRetriesLeavesOneSend(int status)
    {
        var transport = new Transport(_ => Json(status, """{"error":{"message":"busy"}}"""));
        using var host = Host(transport, custom: true);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAIProviderDefaults.HttpClientName);
        using var sdk = SdkClient(http);

        var error = await Assert.ThrowsAnyAsync<ClientResultException>(() => sdk.GetResponseAsync(Messages));

        Assert.Equal(status, error.Status);
        Assert.Single(transport.Calls);
    }
}
