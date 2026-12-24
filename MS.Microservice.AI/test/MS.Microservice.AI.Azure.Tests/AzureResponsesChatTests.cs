using Microsoft.Extensions.AI;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using Xunit;

namespace MS.Microservice.AI.Azure.Tests;

public sealed class AzureResponsesChatTests
{
    private const string ModelName = "reasoning";
    private const string Chat = "AzureCloud:CHAT";

    [Fact]
    public async Task ResponsesUsesTheAzureDeploymentAndMapsStructuredInputAndOutput()
    {
        using var data = JsonDocument.Parse("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"],"additionalProperties":false}""");
        using var handler = new RecordingHandler(async (message, token) =>
        {
            Assert.Equal(HttpMethod.Post, message.Method);
            Assert.Equal("https://responses.azure.invalid/openai/v1/responses", message.RequestUri!.AbsoluteUri);
            Assert.Equal("test-key", Assert.Single(message.Headers.GetValues("api-key")));
            Assert.Null(message.Headers.Authorization);
            using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            var request = body.RootElement;
            Assert.Equal("responses-deployment", request.GetProperty("model").GetString());
            Assert.Equal("system", request.GetProperty("input")[0].GetProperty("role").GetString());
            Assert.Equal("Give a short answer", request.GetProperty("input")[0].GetProperty("content")[0].GetProperty("text").GetString());
            Assert.Equal("Hello", request.GetProperty("input")[1].GetProperty("content")[0].GetProperty("text").GetString());
            Assert.Equal(128, request.GetProperty("max_output_tokens").GetInt32());
            Assert.False(request.GetProperty("store").GetBoolean());
            Assert.False(request.TryGetProperty("messages", out _));
            Assert.False(request.TryGetProperty("max_completion_tokens", out _));
            var format = request.GetProperty("text").GetProperty("format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.Equal("response", format.GetProperty("name").GetString());
            Assert.True(format.GetProperty("strict").GetBoolean());
            Assert.Equal("object", format.GetProperty("schema").GetProperty("type").GetString());
            var result = JsonResponse("""
                {
                  "id": "response-1", "model": "actual-model", "status": "completed",
                  "output": [
                    {"type":"reasoning"},
                    {"type":"message","role":"assistant","content":[{"type":"output_text","text":"{\"answer\":"},{"type":"output_text","text":"\"ok\"}"}]}
                  ],
                  "usage": {"input_tokens": 8, "output_tokens": 4, "total_tokens": 12}
                }
                """);
            result.Headers.Add("apim-request-id", "apim-1");
            return result;
        });
        using var services = BuildServices(handler);

        var response = await services.GetRequiredService<IChatClient>().GetResponseAsync(
            [new(ChatRole.System, "Give a short answer"), new(ChatRole.User, "Hello")], new AIChatOptions
            {
                Provider = "Azure",
                ModelId = ModelName,
                ResponseFormat = ChatResponseFormat.ForJsonSchema(data.RootElement, "response"),
                MaxOutputTokens = 128,
            });

        Assert.Equal("{\"answer\":\"ok\"}", response.Text);
#pragma warning disable OPENAI001
        Assert.IsType<global::OpenAI.Responses.ResponseResult>(response.RawRepresentation);
#pragma warning restore OPENAI001
        Assert.Equal("actual-model", response.ModelId);
        Assert.Equal("apim-1", response.AdditionalProperties![AIChatMetadata.ProviderRequestId]);
        Assert.Equal("stop", response.FinishReason?.Value);
        Assert.Equal(8, response.Usage!.InputTokenCount);
        Assert.Equal(4, response.Usage!.OutputTokenCount);
        Assert.Equal(12, response.Usage!.TotalTokenCount);
    }

    [Fact]
    public async Task ResponsesStreamUsesTerminalEventAndMapsIncompleteUsage()
    {
        using var handler = new RecordingHandler(async (message, token) =>
        {
            Assert.Equal("text/event-stream", Assert.Single(message.Headers.Accept).MediaType);
            using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            var request = body.RootElement;
            Assert.True(request.GetProperty("stream").GetBoolean());
            Assert.False(request.GetProperty("store").GetBoolean());
            Assert.False(request.TryGetProperty("previous_response_id", out _));
            Assert.False(request.TryGetProperty("conversation", out _));
            Assert.Equal("responses-deployment", request.GetProperty("model").GetString());
            Assert.Equal("Hello", request.GetProperty("input")[0].GetProperty("content")[0].GetProperty("text").GetString());
            return SseResponse(
                Event("""{"type":"response.created","response":{"id":"response-stream","model":"actual-model"}}""") +
                ": heartbeat\r\n\r\nevent: response.output_text.delta\r\ndata: {\"type\":\"response.output_text.delta\",\r\ndata: \"delta\":\"partial\"}\r\n\r\n" +
                Event("""
                    {"type":"response.incomplete","response":{"id":"response-stream","status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[],"usage":{"input_tokens":3,"output_tokens":2,"total_tokens":5}}}
                    """));
        });
        using var services = BuildServices(handler);

        var stream = services.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions());
        var chunks = new List<ChatResponseUpdate>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }

        Assert.Equal(2, chunks.Count);
#pragma warning disable OPENAI001
        Assert.IsType<global::OpenAI.Responses.StreamingResponseOutputTextDeltaUpdate>(chunks[0].RawRepresentation);
#pragma warning restore OPENAI001
        Assert.Equal("partial", chunks[0].Text);
        Assert.False(chunks[0].FinishReason.HasValue);
        Assert.True(chunks[1].FinishReason.HasValue);
        Assert.Equal("length", chunks[1].FinishReason?.Value);
        Assert.Equal(5, chunks[1].Contents.OfType<UsageContent>().Single().Details.TotalTokenCount);
        Assert.Equal("actual-model", chunks[1].ModelId);
        Assert.Equal("response-stream", chunks[1].AdditionalProperties![AIChatMetadata.ProviderRequestId]);
    }

    [Theory]
    [InlineData("data: [DONE]\n\n", AIErrorCodes.ResponseInvalid)]
    [InlineData("data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"server_error\"}}}\n\n", AIErrorCodes.ProviderUnavailable)]
    [InlineData("", AIErrorCodes.ResponseInvalid)]
    public async Task InterruptedOrFailedResponsesStreamIsNotRetriedAfterSendingText(string suffix, string errorCode)
    {
        using var handler = new RecordingHandler((_, _) => Task.FromResult(SseResponse(
            Event("""{"type":"response.output_text.delta","delta":"partial"}""") + suffix)));
        using var services = BuildServices(handler);
        await using var stream = services.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions()).GetAsyncEnumerator();

        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("partial", stream.Current.Text);
        var error = await Assert.ThrowsAsync<AIProviderException>(async () => { await stream.MoveNextAsync(); });

        Assert.Equal(errorCode, error.ErrorCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task InvalidResponseBodyRetainsTheHttpStatusWithoutARequestId()
    {
        using var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse("{")));
        using var services = BuildServices(handler);
        var failure = await Assert.ThrowsAsync<AIProviderException>(async () =>
            await services.GetRequiredService<IChatClient>().GetResponseAsync("Hello", CreateOptions()));

        Assert.Equal(AIErrorCodes.ResponseInvalid, failure.ErrorCode);
        Assert.Equal((int)HttpStatusCode.OK, failure.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ExplicitRefusalIsAContentSafetyFailure()
    {
        using var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse("""
            {"id":"refusal-1","status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"refusal","refusal":"No."}]}]}
            """)));
        using var services = BuildServices(handler);

        var error = await Assert.ThrowsAsync<AIContentSafetyException>(async () =>
            await services.GetRequiredService<IChatClient>().GetResponseAsync("Hello", CreateOptions()));

        Assert.Equal("refusal-1", error.ProviderRequestId);
    }

    [Theory]
    [InlineData("Unsupported parameter: 'text.format'", AIErrorCodes.UnsupportedResponseFormat)]
    [InlineData("Unsupported parameter: 'text.format.schema'", AIErrorCodes.InvalidRequest)]
    [InlineData("Invalid schema for text.format: oneOf is not supported", AIErrorCodes.InvalidRequest)]
    public async Task OnlyUnsupportedTextFormatAllowsFallback(string message, string expected)
    {
        var body = JsonSerializer.Serialize(new
        {
            code = "unsupported_parameter",
            message
        });
        using var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(body, HttpStatusCode.BadRequest)));
        using var services = BuildServices(handler);

        var error = await Assert.ThrowsAsync<AIProviderException>(async () =>
            await services.GetRequiredService<IChatClient>().GetResponseAsync("Hello", CreateOptions(ChatResponseFormat.Json)));

        Assert.Equal(expected, error.ErrorCode);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R02_TextAndJsonObjectHaveDistinctWireFormats(bool json)
    {
        using var handler = new RecordingHandler(async (message, token) =>
        {
            using var content = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            if (json)
            {
                Assert.Equal("json_object", content.RootElement.GetProperty("text").GetProperty("format").GetProperty("type").GetString());
            }
            else
            {
                Assert.False(content.RootElement.TryGetProperty("text", out _));
            }
            Assert.False(content.RootElement.TryGetProperty("previous_response_id", out _));
            return JsonResponse("""{"status":"completed","output":[]}""");
        });
        using var services = BuildServices(handler);
        await services.GetRequiredService<IChatClient>().GetResponseAsync("Hello", CreateOptions(json ? ChatResponseFormat.Json : ChatResponseFormat.Text));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R03_CompletedResponseEmitsTextOnce(bool hasDelta)
    {
        var delta = hasDelta ? Event("""{"type":"response.output_text.delta","delta":"你好"}""") : "";
        var completed = Event("""
            {"type":"response.completed","response":{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"你"},{"type":"output_text","text":"好"}]}],"usage":{"input_tokens":2,"output_tokens":1,"total_tokens":3}}}
            """);
        using var handler = new RecordingHandler((_, _) => Task.FromResult(SseResponse(delta + completed)));
        using var services = BuildServices(handler);
        var chunks = new List<ChatResponseUpdate>();
        await foreach (var chunk in services.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions()))
        {
            chunks.Add(chunk);
        }
        Assert.Equal("你好", string.Concat(chunks.Select(chunk => chunk.Text)));
        Assert.Equal("stop", Assert.Single(chunks, chunk => chunk.FinishReason.HasValue).FinishReason?.Value);
        Assert.Equal(3, chunks.Last().Contents.OfType<UsageContent>().Single().Details.TotalTokenCount);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("""{"type":"response.completed","response":{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"unsafe"},{"type":"refusal","refusal":"blocked"}]}]}}""", AIErrorCodes.ContentFiltered)]
    [InlineData("""{"type":"response.completed","response":{"status":"completed"}}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"type":"response.completed","response":{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"missing role"}]}]}}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"type":"response.completed","response":{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[]}}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"type":"response.output_text.delta","delta":null}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("[DONE]", AIErrorCodes.ResponseInvalid)]
    [InlineData("{", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"type":"response.incomplete","response":{"status":"incomplete","incomplete_details":{"reason":"content_filter"}}}""", AIErrorCodes.ContentFiltered)]
    [InlineData("""{"type":"response.completed","response":{"status":"unknown","output":[]}}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"type":"response.refusal.delta"}""", AIErrorCodes.ContentFiltered)]
    [InlineData("""{"type":"response.refusal.done"}""", AIErrorCodes.ContentFiltered)]
    [InlineData("""{"type":"error","code":"rate_limit_exceeded"}""", AIErrorCodes.RateLimited)]
    [InlineData("""{"type":"response.failed","response":{"error":{"code":"invalid_prompt"}}}""", AIErrorCodes.InvalidRequest)]
    public async Task R04_R05_NeverCompleteOnErrorOrMissingTerminal(string frame, string code)
    {
        using var handler = new RecordingHandler((_, _) => Task.FromResult(SseResponse(Event(frame))));
        using var services = BuildServices(handler);
        await using var stream = services.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions()).GetAsyncEnumerator();
        var error = await Assert.ThrowsAnyAsync<AIProviderException>(async () =>
        {
            await stream.MoveNextAsync();
        });
        Assert.Equal(code, error.ErrorCode);
        Assert.Equal(200, error.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task R04_MultilineDataUsesOneEventBudget()
    {
        var body = "data: {\"type\":\"response.output_text.delta\",\ndata: \"delta\":\"123456789012345678901234567890\"}\n\n";
        using var handler = new RecordingHandler((_, _) => Task.FromResult(SseResponse(body)));
        using var services = BuildServices(handler, maxLine: 60);
        await using var stream = services.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions()).GetAsyncEnumerator();
        var error = await Assert.ThrowsAsync<AIProviderException>(async () =>
        {
            await stream.MoveNextAsync();
        });
        Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("""{"status":"failed","error":{"code":"rate_limit_exceeded"}}""", AIErrorCodes.RateLimited)]
    [InlineData("""{"status":"failed","error":{"code":"invalid_prompt"}}""", AIErrorCodes.InvalidRequest)]
    [InlineData("""{"status":"completed","error":{"code":"server_error"},"output":[]}""", AIErrorCodes.ProviderUnavailable)]
    [InlineData("""{"status":"incomplete","incomplete_details":{"reason":"content_filter"}}""", AIErrorCodes.ContentFiltered)]
    [InlineData("""{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"unsafe"},{"type":"refusal","refusal":"blocked"}]}]}""", AIErrorCodes.ContentFiltered)]
    [InlineData("""{"status":"completed","output":[{"type":"message","content":[{"type":"refusal","refusal":"blocked"}]}]}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"status":"completed","output":[],"usage":{"total_tokens":2147483648}}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"status":"completed","output":[{"type":"message","role":"assistant"}]}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text"}]}]}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"status":"completed"}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"status":"unknown","output":[]}""", AIErrorCodes.ResponseInvalid)]
    public async Task R05_InvalidOrRefusedResponsesPreserveSendEvidence(string payload, string code)
    {
        using var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(payload)));
        using var services = BuildServices(handler);
        var error = await Assert.ThrowsAnyAsync<AIProviderException>(() =>
            services.GetRequiredService<IChatClient>().GetResponseAsync("Hello", CreateOptions()));
        Assert.Equal(code, error.ErrorCode);
        Assert.Equal(200, error.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task R01_R02_R03_PreserveHistoryOptionalSchemaAndOutputOrder()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"answer":{"type":"string"},"optional":{"type":"number"}},"required":["answer"]}""");
        using var handler = new RecordingHandler(async (message, token) =>
        {
            using var doc = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            var request = doc.RootElement;
            var input = request.GetProperty("input").EnumerateArray().ToArray();
            Assert.Equal(["system", "user", "assistant", "user"], input.Select(x => x.GetProperty("role").GetString()));
            Assert.Equal(["rule", "first", "reply", "next"], input.Select(x => x.GetProperty("content")[0].GetProperty("text").GetString()));
            Assert.False(request.GetProperty("store").GetBoolean());
            Assert.False(request.TryGetProperty("previous_response_id", out _));
            Assert.False(request.TryGetProperty("conversation", out _));
            var format = request.GetProperty("text").GetProperty("format");
            Assert.False(format.GetProperty("strict").GetBoolean());
            Assert.True(JsonElement.DeepEquals(schema.RootElement, format.GetProperty("schema")));
            return JsonResponse("""
                {"status":"completed","output":[
                  {"type":"message","role":"assistant","content":[{"type":"output_text","text":"a"}]},
                  {"type":"message","role":"assistant","content":[{"type":"output_text","text":"b"}]}]}
                """);
        });
        using var services = BuildServices(handler);
        var options = new AIChatOptions
        {
            Provider = "Azure",
            ModelId = ModelName,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement, "result"),
            Strict = false
        };
        var response = await services.GetRequiredService<IChatClient>().GetResponseAsync(
            [new(ChatRole.System, "rule"), new(ChatRole.User, "first"), new(ChatRole.Assistant, "reply"), new(ChatRole.User, "next")], options);
        Assert.Equal("ab", response.Text);
        Assert.Null(response.Usage);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task R04_T03_MultilineBudgetCountsTheSeparator()
    {
        const string first = """{"type":"response.output_text.delta",""";
        var second = "\"delta\":\"" + new string('好', 100) + "\"}";
        var limit = first.Length + 1 + second.Length;
        var terminal = Event("""{"type":"response.completed","response":{"status":"completed","output":[]}}""");
        var body = $"data: {first}\ndata: {second}\n\n" + terminal;
        using var handler = new RecordingHandler((_, _) => Task.FromResult(SseResponse(body)));
        using var exact = BuildServices(handler, limit);
        var chunks = await exact.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions()).ToListAsync();
        Assert.Equal(new string('好', 100), chunks[0].Text);
        Assert.Equal(ChatFinishReason.Stop, chunks[^1].FinishReason);

        using var over = BuildServices(handler, limit - 1);
        var error = await Assert.ThrowsAsync<AIProviderException>(() =>
            over.GetRequiredService<IChatClient>().GetStreamingResponseAsync("Hello", CreateOptions()).ToListAsync().AsTask());
        Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
        Assert.Equal(2, handler.Calls);
    }

    private static AIChatOptions CreateOptions(ChatResponseFormat? format = null) => new()
    {
        ResponseFormat = format,
        Provider = "Azure",
        ModelId = ModelName,
    };

    private static ServiceProvider BuildServices(RecordingHandler handler, int maxLine = 1024 * 1024)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [Chat + ":Resources:main:Endpoint"] = "https://responses.azure.invalid/",
            [Chat + ":Resources:main:Secret"] = "test-key",
            [$"{Chat}:Models:{ModelName}:Resource"] = "main",
            [$"{Chat}:Models:{ModelName}:Deployment"] = "responses-deployment",
            [$"{Chat}:Models:{ModelName}:Api"] = "Responses",
            ["AI:Providers:Azure:MaxRetryAttempts"] = "1",
            ["AI:Providers:Azure:MaxStreamLineCharacters"] = maxLine.ToString(),
        }).Build();
        var services = new ServiceCollection();
        services.AddMicroserviceAI(configuration).AddAzure();
        services.AddHttpClient("MS.Microservice.AI.Azure").ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage SseResponse(string events) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(events, Encoding.UTF8, "text/event-stream"),
    };

    private static string Event(string data) => $"data: {data}\n\n";

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls
        {
            get; private set;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return respond(request, cancellationToken);
        }
    }
}
