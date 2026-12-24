using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using Xunit;

namespace MS.Microservice.AI.OpenAI.Tests;

// 让每个入口使用同一组输入和断言。只在最后一个 HTTP 处理器替换网络，保留真实的序列化和重试。
public sealed class ChatProtocolTests
{
    private const string Schema = """
        {"type":"object","properties":{"answer":{"type":["string","null"],"enum":["好",null]}},
         "required":["answer"],"additionalProperties":false}
        """;
    private const string Success = """
        {"id":"resp-9","model":"actual","choices":[{"message":{"role":"assistant","content":"好"},"finish_reason":"stop"}],
         "usage":{"prompt_tokens":2,"completion_tokens":1,"total_tokens":3}}
        """;
    private const string Delta = "data: {\"choices\":[{\"delta\":{\"content\":\"好\"}}]}";
    private const string Done = "data: [DONE]";
    private const string StreamBody = "\uFEFF: keep-alive\r\n\r\n" + Delta + "\r\n\r\n" +
        "data: {\"choices\":[{\"delta\":{}}]}\r\n\r\n" +
        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\r\n\r\n" +
        "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":2,\"completion_tokens\":1,\"total_tokens\":3}}\r\n\r\n" + Done;
    private static readonly AIChatRequest Request = new()
    {
        Messages = [new("system", "规则"), new("user", "题"), new("assistant", "答"), new("user", "续")],
    };

    private static void Register(AIBuilder builder) => builder.AddOpenAI();

    private static Task<AIChatResponse> Complete(IServiceProvider services, AIChatRequest request,
        CancellationToken token = default) =>
        services.GetRequiredService<IAIChatClient>().GetResponseAsync(request, token).AsTask();

    private static IAsyncEnumerable<AIChatStreamChunk> Stream(IServiceProvider services, AIChatRequest request,
        CancellationToken token = default) =>
        services.GetRequiredService<IAIChatClient>().StreamAsync(request, token);

    private static ServiceProvider Host(Transport transport, bool custom = false, int retries = 0,
        int? maxBytes = null, int? maxLine = null, int? timeout = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["AI:DefaultProvider"] = "OpenAI",
            ["AI:Providers:OpenAI:ApiKey"] = "offline",
            ["AI:Providers:OpenAI:Headers:X-Route"] = "test",
            ["AI:Providers:OpenAI:MaxRetryAttempts"] = retries.ToString(),
            ["AI:Providers:OpenAI:ConcurrencyLimit"] = "1",
            ["AI:Models:Chat:Default:Provider"] = "OpenAI",
            ["AI:Models:Chat:Default:Model"] = "default-model",
            ["AI:Models:Chat:Exam:Provider"] = "OpenAI",
            ["AI:Models:Chat:Exam:Model"] = "scenario-model"
        };
        if (custom)
        {
            settings["AI:Providers:OpenAI:BaseAddress"] = "https://offline.invalid/proxy/v2";
        }
        if (maxBytes.HasValue)
        {
            settings["AI:Providers:OpenAI:MaxResponseBytes"] = maxBytes.ToString();
            settings["AI:Providers:OpenAI:MaxErrorResponseBytes"] = maxBytes.ToString();
        }
        if (maxLine.HasValue)
        {
            settings["AI:Providers:OpenAI:MaxStreamLineCharacters"] = maxLine.ToString();
        }
        if (timeout.HasValue)
        {
            settings["AI:Providers:OpenAI:TimeoutSeconds"] = timeout.ToString();
        }

        var services = new ServiceCollection();
        Register(services.AddMicroserviceAI(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()));
        services.AddHttpClient(OpenAIProviderDefaults.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => transport);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("text", false)]
    [InlineData("json", false)]
    [InlineData("schema", false)]
    [InlineData("schema", true)]
    public async Task C01_C02_C03_C05_C06_WireAndReply(string format, bool strict)
    {
        var transport = new Transport();
        var custom = format != "text";
        using var host = Host(transport, custom);
        var request = Request with
        {
            Model = custom ? "override" : null,
            Temperature = custom ? 0.3 : null,
            TopP = custom ? 0.75 : null,
            MaxOutputTokens = custom ? 128 : null,
            ResponseFormat = format switch
            {
                "json" => AIChatResponseFormat.JsonObject,
                "schema" => AIChatResponseFormat.JsonSchema("answer", JsonSerializer.Deserialize<JsonElement>(Schema), strict),
                _ => AIChatResponseFormat.Text
            }
        };

        var result = await Complete(host, request);

        var expected = ExpectedBody(custom ? "override" : "default-model");
        if (custom)
        {
            expected["temperature"] = 0.3;
            expected["top_p"] = 0.75;
            expected["max_tokens"] = 128;
            expected["response_format"] = format == "json"
                ? new
                {
                    type = "json_object"
                }
                : new
                {
                    type = "json_schema",
                    json_schema = new
                    {
                        name = "answer",
                        strict,
                        schema = JsonSerializer.Deserialize<JsonElement>(Schema)
                    }
                };
        }
        AssertRequest(transport, expected, custom);
        Assert.Equal(("OpenAI", "actual", "好", "stop", "req-7"),
            (result.Provider, result.Model, result.Text, result.FinishReason, result.ProviderRequestId));
        Assert.Equal(new AIUsage { InputTokens = 2, OutputTokens = 1, TotalTokens = 3 }, result.Usage);
    }

    [Theory]
    [InlineData("eXaM", null, "scenario-model")]
    [InlineData("missing", null, "default-model")]
    [InlineData("Exam", "override", "override")]
    public async Task C01_SelectsScenarioBeforeSending(string scenario, string? model, string expected)
    {
        var transport = new Transport();
        using var host = Host(transport);
        await Complete(host, Request with
        {
            Scenario = scenario,
            Model = model
        });
        AssertRequest(transport, ExpectedBody(expected));
    }

    [Fact]
    public async Task C04_SchemaFactoryAndRoutingRejectInvalidDataBeforeSend()
    {
        var transport = new Transport();
        using var host = Host(transport);
        var schema = JsonSerializer.Deserialize<JsonElement>(Schema);
        Assert.Throws<ArgumentException>(() => AIChatResponseFormat.JsonSchema("", schema));
        Assert.Throws<ArgumentException>(() => AIChatResponseFormat.JsonSchema("name", schema.GetProperty("required")));
        await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, Request with { Provider = "OpenAI" }));
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task C02_SamplingPreservesDoublePrecisionAtUpperBoundary()
    {
        var transport = new Transport();
        using var host = Host(transport);
        await Complete(host, Request with
        {
            Temperature = 1.99999999
        });
        var expected = ExpectedBody("default-model");
        expected["temperature"] = 1.99999999;
        AssertRequest(transport, expected);
    }

    [Fact]
    public async Task C04_InvalidInputDoesNotReachTransport()
    {
        var transport = new Transport();
        using var host = Host(transport);
        foreach (var invalid in new[]
        {
            Request with { Messages = [] },
            Request with { Temperature = 2 },
            Request with { TopP = 0 },
            Request with { MaxOutputTokens = -1 }
        })
        {
            await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, invalid));
        }
        await Assert.ThrowsAsync<AIConfigurationException>(() =>
            ReadStream(host, [], Request with
            {
                ResponseFormat = AIChatResponseFormat.JsonObject
            }));
        Assert.Empty(transport.Calls);
    }

    [Theory]
    [InlineData("{}", 0)]
    [InlineData("{\"prompt_tokens\":2,\"completion_tokens\":1,\"total_tokens\":8}", 8)]
    public async Task C06_PreservesMissingOrConflictingUsageAndFallsBackToBodyId(string usage, int total)
    {
        var body = Success.Replace("\"stop\"", "\"length\"");
        body = body[..body.LastIndexOf(',', body.IndexOf("\"usage\"", StringComparison.Ordinal))] +
            (total == 0 ? "}" : ",\"usage\":" + usage + "}");
        var transport = new Transport(_ => Json(200, body)) { RequestId = null };
        using var host = Host(transport);
        var reply = await Complete(host, Request);
        Assert.Equal(("resp-9", "length", total), (reply.ProviderRequestId, reply.FinishReason, reply.Usage.TotalTokens));
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task C06_OverflowIsNotAZeroOrNegativeTokenCharge()
    {
        var transport = new Transport(_ => Json(200, Success.Replace("\"total_tokens\":3", "\"total_tokens\":2147483648")));
        using var host = Host(transport, retries: 2);
        await Assert.ThrowsAsync<JsonException>(() => Complete(host, Request));
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData("""{"error":{},"choices":[{"message":{"content":"partial"}}]}""", AIErrorCodes.ProviderUnavailable)]
    [InlineData("""{"choices":[{"error":{},"message":{"content":"partial"}}]}""", AIErrorCodes.ProviderUnavailable)]
    [InlineData("""{"choices":[{"finish_reason":"error","message":{"content":"partial"}}]}""", AIErrorCodes.ProviderUnavailable)]
    [InlineData("""{"choices":[]}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("""{"choices":[null]}""", AIErrorCodes.ResponseInvalid)]
    [InlineData("{}", AIErrorCodes.ResponseInvalid)]
    public async Task C07_EmbeddedFailureIsNotAnAnswer(string json, string code)
    {
        var transport = new Transport(_ => Json(200, json));
        using var host = Host(transport, retries: 2);
        var error = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host, Request));
        Assert.Equal((code, 200, "req-7", false), (error.ErrorCode, error.StatusCode, error.ProviderRequestId, error.IsTransient));
        Assert.DoesNotContain("partial", error.ToString());
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(400, "unsupported response_format", AIErrorCodes.UnsupportedResponseFormat, false)]
    [InlineData(400, "bad input", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "content_filter", AIErrorCodes.ContentFiltered, false)]
    [InlineData(401, "bad key", AIErrorCodes.ProviderAuthenticationFailed, false)]
    [InlineData(403, "forbidden", AIErrorCodes.ProviderAuthenticationFailed, false)]
    [InlineData(429, "slow", AIErrorCodes.RateLimited, true)]
    [InlineData(500, "down", AIErrorCodes.ProviderUnavailable, true)]
    [InlineData(503, "busy", AIErrorCodes.ProviderUnavailable, true)]
    public async Task C08_StatusAndRetryClassification(int status, string message, string code, bool transient)
    {
        var transport = new Transport(_ =>
        {
            var response = Json(status, JsonSerializer.Serialize(new
            {
                error = new
                {
                    message
                }
            }));
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(4));
            return response;
        });
        using var host = Host(transport, retries: transient ? 0 : 2);
        var error = await Assert.ThrowsAnyAsync<AIProviderException>(() => Complete(host, Request));
        Assert.Equal((code, status, "req-7", transient), (error.ErrorCode, error.StatusCode, error.ProviderRequestId, error.IsTransient));
        if (status == 429)
        {
            Assert.IsType<AIRateLimitException>(error);
            Assert.Equal(TimeSpan.FromSeconds(4), error.RetryAfter);
        }
        if (code == AIErrorCodes.ContentFiltered)
        {
            Assert.IsType<AIContentSafetyException>(error);
        }
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S01_S05_FragmentedUtf8AndTrailingUsage()
    {
        var transport = new Transport(_ => Sse(StreamBody));
        using var host = Host(transport);
        var chunks = new List<AIChatStreamChunk>();
        await ReadStream(host, chunks);
        var expected = ExpectedBody("default-model");
        expected["stream"] = true;
        expected["stream_options"] = new
        {
            include_usage = true
        };
        AssertRequest(transport, expected);
        AssertCompleted(chunks);
    }

    [Theory]
    [InlineData(Done, "stop")]
    [InlineData("data: {\"choices\":[{\"finish_reason\":\"length\"}]}", "length")]
    public async Task S02_EitherCompletionSignalSuffices(string body, string reason)
    {
        var transport = new Transport(_ => Sse(body));
        using var host = Host(transport);
        var chunks = new List<AIChatStreamChunk>();
        await ReadStream(host, chunks);
        var last = Assert.Single(chunks);
        Assert.True(last.IsFinal);
        Assert.Equal(reason, last.FinishReason);
        Assert.Null(last.Usage);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData("", "", AIErrorCodes.ResponseInvalid)]
    [InlineData(": ping\n\n", "", AIErrorCodes.ResponseInvalid)]
    [InlineData(Delta, "好", AIErrorCodes.ResponseInvalid)]
    [InlineData(Delta + "\n\ndata: {\"choices\":[null]}\n\n" + Done, "好", AIErrorCodes.ResponseInvalid)]
    [InlineData(Delta + "\n\ndata: {\"error\":{}}\n\n" + Done, "好", AIErrorCodes.ProviderUnavailable)]
    [InlineData(Delta + "\n\ndata: {\"choices\":[{\"error\":{},\"delta\":{\"content\":\"x\"}}]}\n\n" + Done, "好", AIErrorCodes.ProviderUnavailable)]
    [InlineData(Delta + "\n\ndata: {\"choices\":[{\"finish_reason\":\"error\"}]}\n\n" + Done, "好", AIErrorCodes.ProviderUnavailable)]
    public async Task S03_S04_S05_NoFalseSuccessOrReplay(string body, string delivered, string code)
    {
        var transport = new Transport(_ => Sse(body));
        using var host = Host(transport, retries: 2);
        var chunks = new List<AIChatStreamChunk>();
        var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, chunks));
        Assert.Equal(code, error.ErrorCode);
        Assert.False(error.IsTransient);
        Assert.Equal("req-7", error.ProviderRequestId);
        Assert.Equal(delivered, string.Concat(chunks.Select(c => c.DeltaText)));
        Assert.DoesNotContain(chunks, c => c.IsFinal);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S05_MalformedJsonRetainsParserFailure()
    {
        var transport = new Transport(_ => Sse("data: {\n\n" + Done));
        using var host = Host(transport, retries: 2);
        await Assert.ThrowsAsync<JsonException>(() => ReadStream(host, []));
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(429, 2)]
    [InlineData(503, 3)]
    public async Task T01_RetriesRebuildTheSameRequest(int status, int count)
    {
        var transport = new Transport(attempt =>
        {
            if (status == 429 && attempt == 2)
            {
                return Json(200, Success);
            }
            var response = Json(status, "{}");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return response;
        });
        using var host = Host(transport, retries: 2);
        if (status == 429)
        {
            Assert.Equal("好", (await Complete(host, Request)).Text);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host, Request));
            Assert.True(failure.IsTransient);
            Assert.Equal(503, failure.StatusCode);
        }
        Assert.Equal(count, transport.Calls.Count);
        Assert.All(transport.Calls, call => Assert.Equal(transport.Calls[0], call));
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task T01_RetryAfterDateSurvivesTheTransport()
    {
        var transport = new Transport(_ =>
        {
            var response = Json(429, "{}");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(5));
            return response;
        });
        using var host = Host(transport);
        var error = await Assert.ThrowsAsync<AIRateLimitException>(() => Complete(host, Request));
        Assert.InRange(error.RetryAfter!.Value, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
        Assert.Single(transport.Calls);
    }

    [Theory]
    [InlineData(200, false, true)]
    [InlineData(200, false, false)]
    [InlineData(400, false, true)]
    [InlineData(400, false, false)]
    [InlineData(400, true, true)]
    [InlineData(400, true, false)]
    public async Task T02_ResponseBudgetBeforeParsing(int status, bool streaming, bool exact)
    {
        var body = status == 200 ? Success : """{"error":{"message":"拒绝"}}""";
        var transport = new Transport(_ =>
        {
            var response = Json(status, body);
            response.Content.Headers.ContentLength = 1;
            return response;
        });
        using var host = Host(transport, retries: 2, maxBytes: Encoding.UTF8.GetByteCount(body) - (exact ? 0 : 1));
        if (exact && status == 200)
        {
            Assert.Equal("好", (await Complete(host, Request)).Text);
        }
        else
        {
            var error = await Assert.ThrowsAsync<AIProviderException>(() =>
                streaming ? ReadStream(host, []) : Complete(host, Request));
            Assert.Equal(exact ? AIErrorCodes.InvalidRequest : AIErrorCodes.ResponseInvalid, error.ErrorCode);
            Assert.False(error.IsTransient);
        }
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(Delta)]
    [InlineData(":")]
    [InlineData(" ")]
    public async Task T03_EnforcesCharacterBudgetBeforeSkippingLines(string prefix)
    {
        foreach (var over in new[] { false, true })
        {
            var line = prefix.PadRight(Delta.Length + (over ? 1 : 0));
            var transport = new Transport(_ => Sse(line + "\r\n\r\n" + Done));
            using var host = Host(transport, maxLine: Delta.Length);
            var chunks = new List<AIChatStreamChunk>();
            if (over)
            {
                var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, chunks));
                Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
                Assert.Empty(chunks);
            }
            else
            {
                await ReadStream(host, chunks);
                Assert.True(chunks.Last().IsFinal);
            }
            Assert.True(transport.Disposed);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S06_T04_CancellationAndTimeoutReleaseTheSlot(bool cancel)
    {
        var stalled = new PausingStream();
        var transport = new Transport(n => n == 1 ? new(HttpStatusCode.OK) { Content = new StreamContent(stalled) } : Json(200, Success));
        using var host = Host(transport, retries: 2, timeout: cancel ? 30 : 1);
        using var cancellation = new CancellationTokenSource();
        var call = ReadStream(host, [], token: cancellation.Token);
        await stalled.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel)
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
        else
        {
            await Assert.ThrowsAsync<AITimeoutException>(() => call);
        }
        Assert.True(stalled.Disposed);
        Assert.Single(transport.Calls);
        Assert.Equal("好", (await Complete(host, Request).WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(2, transport.Calls.Count);
    }

    private static async Task ReadStream(IServiceProvider host, List<AIChatStreamChunk> chunks, AIChatRequest? request = null,
        CancellationToken token = default)
    {
        await foreach (var chunk in Stream(host, request ?? Request, token))
        {
            chunks.Add(chunk);
        }
    }

    private static Dictionary<string, object> ExpectedBody(string model) => new()
    {
        ["model"] = model,
        ["messages"] = Request.Messages.Select(m => new { role = m.Role, content = m.Content }),
        ["stream"] = false
    };

    private static void AssertRequest(Transport transport, Dictionary<string, object> expected, bool custom = false)
    {
        var call = Assert.Single(transport.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal(custom ? "https://offline.invalid/proxy/v2/chat/completions" : "https://api.openai.com/v1/chat/completions", call.Url);
        Assert.True(call.Authorized);
        Assert.Equal("test", call.Route);
        Assert.Equal("application/json", call.MediaType);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected), JsonSerializer.Deserialize<JsonElement>(call.Body)),
            $"Expected {JsonSerializer.Serialize(expected)}, actual {call.Body}");
        Assert.True(transport.Disposed);
    }

    private static void AssertCompleted(List<AIChatStreamChunk> chunks)
    {
        Assert.Collection(chunks, text =>
        {
            Assert.False(text.IsFinal);
            Assert.Equal("好", text.DeltaText);
        }, last =>
        {
            Assert.True(last.IsFinal);
            Assert.Empty(last.DeltaText);
            Assert.Equal("stop", last.FinishReason);
            Assert.Equal(new AIUsage { InputTokens = 2, OutputTokens = 1, TotalTokens = 3 }, last.Usage);
        });
        Assert.All(chunks, chunk => Assert.Equal(("OpenAI", "default-model", "req-7"),
            (chunk.Provider, chunk.Model, chunk.ProviderRequestId)));
    }

    private static TrackedResponse Json(int status, string body) =>
        new((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    private static TrackedResponse Sse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StreamContent(new FragmentedStream(Encoding.UTF8.GetBytes(body)))
        {
            Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") }
        }
    };

    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }

    private sealed class PausingStream : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed => !CanRead;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    internal sealed record Sent(HttpMethod Method, string Url, bool Authorized, string Route, string? MediaType, string Body);

    private sealed class TrackedResponse(HttpStatusCode code) : HttpResponseMessage(code)
    {
        internal bool Disposed
        {
            get; private set;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class Transport(Func<int, TrackedResponse>? reply = null) : HttpMessageHandler
    {
        private readonly List<TrackedResponse> responses = [];
        private readonly HashSet<HttpRequestMessage> requests = [];
        internal List<Sent> Calls { get; } = [];
        internal string? RequestId { get; init; } = "req-7";
        internal bool Disposed => responses.Count > 0 && responses.All(r => r.Disposed);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.True(requests.Add(request));
            Calls.Add(new Sent(request.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization is { Scheme: "Bearer", Parameter: "offline" },
                request.Headers.GetValues("X-Route").Single(), request.Content!.Headers.ContentType?.MediaType,
                await request.Content.ReadAsStringAsync(token)));
            var result = reply?.Invoke(Calls.Count) ?? Json(200, Success);
            responses.Add(result);
            if (RequestId is not null)
            {
                result.Headers.Add("x-request-id", RequestId);
                result.Headers.Add("request-id", "lower-priority");
            }
            return result;
        }
    }
}
