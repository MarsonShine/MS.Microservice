using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Tests;
using Xunit;

namespace MS.Microservice.AI.Azure.Tests;

public sealed class AzureResponsesTransportTests() : ChatTransportTestsBase("Azure")
{
    protected override string SuccessBody => """
        {"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"好"}]}],
         "usage":{"input_tokens":2,"output_tokens":1,"total_tokens":3}}
        """;

    protected override string FirstDelta => """data: {"type":"response.output_text.delta","delta":"好"}""";
    private const string Terminal =
        """data: {"type":"response.completed","response":{"status":"completed","output":[],"usage":{"input_tokens":2,"output_tokens":1,"total_tokens":3}}}""" + "\n\n";

    protected override string StreamReply => FirstDelta + "\n\n" + Terminal;

    protected override void RegisterProvider(IServiceCollection services, Dictionary<string, string?> settings, bool custom)
    {
        settings["AI:Models:Chat:Exam:Model"] = "default-model";
        settings["AzureCloud:CHAT:Resources:main:Endpoint"] = "https://responses.azure.invalid/";
        settings["AzureCloud:CHAT:Resources:main:Secret"] = "test-key";
        settings["AzureCloud:CHAT:Models:default-model:Resource"] = "main";
        settings["AzureCloud:CHAT:Models:default-model:Deployment"] = "reasoning";
        settings["AzureCloud:CHAT:Models:default-model:Api"] = "Responses";
        services.AddMicroserviceAI(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).AddAzure();
    }

    [Fact]
    public async Task R01_PreservesConfiguredSamplingPrecision()
    {
        var transport = new Transport(_ => Json(200, SuccessBody));
        using var host = Host(transport, temperature: "1.99999999");
        await Complete(host);
        using var doc = JsonDocument.Parse(Assert.Single(transport.Calls).Body);
        Assert.Equal(1.99999999, doc.RootElement.GetProperty("temperature").GetDouble());
    }

    [Fact]
    public async Task R01_DoesNotSilentlyDropUnknownRoles()
    {
        var transport = new Transport(_ => Json(200, SuccessBody));
        using var host = Host(transport);
        var client = host.GetRequiredService<IChatClient>();
        await Assert.ThrowsAsync<AIConfigurationException>(() =>
            client.GetResponseAsync([new(new ChatRole("unknown"), "rule"), new(ChatRole.User, "question")]));
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task R01_PreservesDeveloperInstructions()
    {
        var transport = new Transport(_ => Json(200, SuccessBody));
        using var host = Host(transport);
        var client = host.GetRequiredService<IChatClient>();
        await client.GetResponseAsync([new(new ChatRole("developer"), "rule"), new(ChatRole.User, "question")]);
        using var doc = JsonDocument.Parse(Assert.Single(transport.Calls).Body);
        var first = doc.RootElement.GetProperty("input")[0];
        Assert.Equal("developer", first.GetProperty("role").GetString());
        Assert.Equal("rule", first.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task T01_AuthenticationFailureNeverRetries()
    {
        var transport = new Transport(_ => Json(401, "{}"));
        using var host = Host(transport, retries: 2);
        var error = await Assert.ThrowsAnyAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(401, error.StatusCode);
        var request = Assert.Single(transport.Calls);
        Assert.Equal("https://responses.azure.invalid/openai/v1/responses", request.Url);
        Assert.Null(request.Authorization);
        Assert.Equal("test-key", request.ApiKey);
        Assert.Equal("test", request.Route);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T02_PrebufferedBodyCannotBypassTheBudget(bool success)
    {
        var body = success ? SuccessBody : """{"error":{"message":"拒绝"}}""";
        var response = Json(success ? 200 : 400, body);
        await response.Content.LoadIntoBufferAsync();
        response.Content.Headers.ContentLength = 1;
        var transport = new Transport(_ => response);
        using var host = Host(transport, retries: 2, maxBytes: Encoding.UTF8.GetByteCount(body) - 1);
        var error = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
        Assert.False(error.IsTransient);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData("data")]
    [InlineData(":")]
    [InlineData(" ")]
    public async Task T03_CheckEveryLineBeforeParsingOrSkipping(string kind)
    {
        const int limit = 180;
        foreach (var length in new[] { limit, limit + 1 })
        {
            var line = (kind == "data" ? FirstDelta : kind).PadRight(length);
            var transport = new Transport(_ => Sse(line + "\r\n\r\n" + Terminal));
            using var host = Host(transport, maxLine: limit);
            var updates = new List<ChatResponseUpdate>();
            if (length > limit)
            {
                var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, updates));
                Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
                Assert.Empty(updates);
            }
            else
            {
                await ReadStream(host, updates);
                Assert.Equal(kind == "data" ? "好" : "", string.Concat(updates.Select(x => x.Text)));
                Assert.Equal(ChatFinishReason.Stop, updates[^1].FinishReason);
            }
            Assert.True(transport.Disposed);
        }
    }

    [Fact]
    public async Task R01_T01_StreamRetriesKeepTheSameStatelessRequest()
    {
        var transport = new Transport(n => n == 1 ? Json(503, "{}") : Sse(StreamReply));
        using var host = Host(transport, retries: 1);
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks, new ChatOptions { MaxOutputTokens = 80 });
        AssertCompleted(chunks);
        Assert.Equal(2, transport.Calls.Count);
        Assert.Equal(transport.Calls[0], transport.Calls[1]);
        var sent = transport.Calls[0];
        Assert.Equal("https://responses.azure.invalid/openai/v1/responses", sent.Url);
        using var doc = JsonDocument.Parse(sent.Body);
        var request = doc.RootElement;
        Assert.Equal(80, request.GetProperty("max_output_tokens").GetInt32());
        Assert.Equal("reasoning", request.GetProperty("model").GetString());
        Assert.False(request.GetProperty("store").GetBoolean());
        Assert.Equal(4, request.GetProperty("input").GetArrayLength());
        Assert.False(request.TryGetProperty("previous_response_id", out _));
    }
}
