using Microsoft.Extensions.AI;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using Xunit;

namespace MS.Microservice.AI.Tests;

// 让每个入口使用同一组输入和断言。只在最后一个 HTTP 处理器替换网络，保留真实的序列化和重试。
public abstract class ChatProtocolTestsBase(string provider, string maxTokenParameter = "max_completion_tokens") : ChatTransportTestsBase(provider)
{
    protected override string SuccessBody => Success;
    protected override string StreamReply => StreamBody;
    protected override string FirstDelta => Delta;

    protected abstract void AssertTarget(Sent call, bool custom);

    [Fact]
    public async Task ProductionCallsUseSdkResponsesForBothOperations()
    {
        var transport = new Transport(index => index == 1 ? Json(200, Success) : Sse(StreamBody));
        using var host = Host(transport);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient($"MS.Microservice.AI.{Provider}");
        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
        var options = new ChatOptions { MaxOutputTokens = 128 };
        var reply = await Complete(host, options);
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks, options);

        Assert.IsType<global::OpenAI.Chat.ChatCompletion>(reply.RawRepresentation);
        Assert.IsType<global::OpenAI.Chat.StreamingChatCompletionUpdate>(chunks.Single(c => c.Text == "好").RawRepresentation);
        Assert.Equal(2, transport.Calls.Count);
        Assert.All(transport.Calls, call =>
        {
            AssertTarget(call, custom: false);
            Assert.Equal("test", call.Route);
            AssertLimit(JsonSerializer.Deserialize<JsonElement>(call.Body), 128);
        });
        Assert.True(transport.Disposed);
    }

    protected const string Schema = """
        {"type":"object","properties":{"answer":{"type":["string","null"],"enum":["好",null]}},
         "required":["answer"],"additionalProperties":false}
        """;
    protected const string Success = """
        {"id":"resp-9","model":"actual","choices":[{"message":{"role":"assistant","content":"好"},"finish_reason":"stop"}],
         "usage":{"prompt_tokens":2,"completion_tokens":1,"total_tokens":3}}
        """;
    protected const string Delta = "data: {\"choices\":[{\"delta\":{\"content\":\"好\"}}]}";
    protected const string Done = "data: [DONE]";
    protected const string StreamBody = "\uFEFF: keep-alive\r\n\r\n" + Delta + "\r\n\r\n" +
        "data: {\"choices\":[{\"delta\":{}}]}\r\n\r\n" +
        "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\r\n\r\n" +
        "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":2,\"completion_tokens\":1,\"total_tokens\":3}}\r\n\r\n" + Done;
    [Theory]
    [InlineData("text", false)]
    [InlineData("json", false)]
    [InlineData("schema", false)]
    [InlineData("schema", true)]
    public async Task C01_C02_C03_C05_C06_WireAndReply(string format, bool strict)
    {
        var transport = new Transport(_ => Json(200, Success));
        var custom = format != "text";
        using var host = Host(transport, custom);
        var request = new AIChatOptions
        {
            ModelId = custom ? "override" : null,
            Temperature = custom ? 0.3f : null,
            TopP = custom ? 0.75f : null,
            MaxOutputTokens = custom ? 128 : null,
            Strict = format != "schema" || strict,
            ResponseFormat = format switch
            {
                "json" => ChatResponseFormat.Json,
                "schema" => ChatResponseFormat.ForJsonSchema(JsonSerializer.Deserialize<JsonElement>(Schema), "answer"),
                _ => ChatResponseFormat.Text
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
        Assert.Equal(("actual", "好", "stop", "resp-9"), (result.ModelId, result.Text, result.FinishReason?.Value, result.ResponseId));
        Assert.Equal(Provider, result.AdditionalProperties![AIChatMetadata.Provider]);
        Assert.Equal("req-7", result.AdditionalProperties![AIChatMetadata.ProviderRequestId]);
        Assert.Equal((2L, 1L, 3L), (result.Usage!.InputTokenCount, result.Usage.OutputTokenCount, result.Usage.TotalTokenCount));
    }

    [Theory]
    [InlineData("eXaM", null, "scenario-model")]
    [InlineData("missing", null, "default-model")]
    [InlineData("Exam", "override", "override")]
    public async Task C01_SelectsScenarioBeforeSending(string scenario, string? model, string expected)
    {
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport);
        await Complete(host, new AIChatOptions
        {
            Scenario = scenario,
            ModelId = model
        });
        AssertRequest(transport, ExpectedBody(expected));
    }

    [Fact]
    public async Task C04_SchemaFactoryAndRoutingRejectInvalidDataBeforeSend()
    {
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport);
        var schema = JsonSerializer.Deserialize<JsonElement>(Schema);
        foreach (var format in new[] { ChatResponseFormat.ForJsonSchema(schema),
            ChatResponseFormat.ForJsonSchema(schema.GetProperty("required"), "name") })
        {
            await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, new ChatOptions { ResponseFormat = format }));
        }
        await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, new AIChatOptions { Provider = Provider }));
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task C02_ConfiguredSamplingPreservesDoublePrecisionAtUpperBoundary()
    {
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport, temperature: "1.99999999");
        await Complete(host);
        var expected = ExpectedBody("default-model");
        expected["temperature"] = 1.99999999;
        AssertRequest(transport, expected);
    }

    [Fact]
    public async Task C03_OptionalFieldsStayOptionalWhenStrictIsFalse()
    {
        var schema = JsonSerializer.Deserialize<JsonElement>("""
            {"type":"object","properties":{"name":{"type":"string"},"detail":{"type":"string"}},
             "required":["name"],"additionalProperties":true}
            """);
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport);
        await Complete(host, new AIChatOptions
        {
            ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "sample"),
            Strict = false
        });

        var wire = JsonSerializer.Deserialize<JsonElement>(Assert.Single(transport.Calls).Body);
        var format = wire.GetProperty("response_format").GetProperty("json_schema");
        Assert.False(format.GetProperty("strict").GetBoolean());
        Assert.True(JsonElement.DeepEquals(schema, format.GetProperty("schema")));
    }

    [Fact]
    public async Task C02_C04_DeveloperInstructionsArePreservedAndUnknownRolesNeverDisappearSilently()
    {
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport);
        var client = host.GetRequiredService<IChatClient>();
        await client.GetResponseAsync([new(new ChatRole("developer"), "规则"), new(ChatRole.User, "题")]);
        await Assert.ThrowsAsync<AIConfigurationException>(() =>
            client.GetResponseAsync([new(new ChatRole("unknown"), "规则"), new(ChatRole.User, "题")]));

        var messages = JsonSerializer.Deserialize<JsonElement>(Assert.Single(transport.Calls).Body).GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("developer", messages[0].GetProperty("role").GetString());
        Assert.Equal("规则", messages[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task C06_MissingFinishReasonIsNotReportedAsStop()
    {
        var transport = new Transport(_ => Json(200, """{"choices":[{"message":{"content":"好"}}]}"""));
        using var host = Host(transport);
        var response = await Complete(host);
        Assert.Null(response.FinishReason);
        Assert.Equal(ChatRole.Assistant, Assert.Single(response.Messages).Role);
        Assert.Equal("default-model", response.ModelId);
    }

    [Fact]
    public async Task C04_InvalidInputDoesNotReachTransport()
    {
        var transport = new Transport(_ => Json(200, Success));
        using var host = Host(transport);
        await Assert.ThrowsAsync<AIConfigurationException>(() => host.GetRequiredService<IChatClient>().GetResponseAsync(Array.Empty<ChatMessage>()));
        foreach (var invalid in new[]
        {
            new AIChatOptions { Temperature = float.NaN },
            new AIChatOptions { TopP = float.PositiveInfinity },
            new AIChatOptions { Temperature = 2 },
            new AIChatOptions { TopP = 0 },
            new AIChatOptions { MaxOutputTokens = -1 }
        })
        {
            await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, invalid));
        }
        await Assert.ThrowsAsync<AIConfigurationException>(() =>
            ReadStream(host, [], new AIChatOptions
            {
                ResponseFormat = ChatResponseFormat.Json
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
        var reply = await Complete(host);
        Assert.Equal("resp-9", reply.AdditionalProperties![AIChatMetadata.ProviderRequestId]);
        Assert.Equal("resp-9", reply.ResponseId);
        Assert.Equal(ChatFinishReason.Length, reply.FinishReason);
        Assert.Equal(total == 0 ? (long?)null : total, reply.Usage?.TotalTokenCount);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task C06_OverflowIsNotAZeroOrNegativeTokenCharge()
    {
        var transport = new Transport(_ => Json(200, Success.Replace("\"total_tokens\":3", "\"total_tokens\":2147483648")));
        using var host = Host(transport, retries: 2);
        var error = await Assert.ThrowsAnyAsync<JsonException>(() => Complete(host));
        Assert.Equal(HttpStatusCode.OK, error.Data[nameof(HttpStatusCode)]);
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
        var error = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(Provider, error.Provider);
        Assert.Equal((code, 200, "req-7", false), (error.ErrorCode, error.StatusCode, error.ProviderRequestId, error.IsTransient));
        Assert.DoesNotContain("partial", error.ToString());
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(400, "unsupported response_format", AIErrorCodes.UnsupportedResponseFormat, false)]
    [InlineData(400, "bad input", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "Unknown format of response_format", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "Invalid type in json_schema", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "Invalid schema for response_format: keyword 'oneOf' is not supported.", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "Unknown parameter: 'response_format.json_schema.strict'", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "Unsupported parameter: 'temperature'. Use response_format instead.", AIErrorCodes.InvalidRequest, false)]
    [InlineData(400, "'response_format' of type 'json_schema' is not supported with this model.", AIErrorCodes.UnsupportedResponseFormat, false)]
    [InlineData(400, "This model does not support response_format", AIErrorCodes.UnsupportedResponseFormat, false)]
    [InlineData(400, "Unknown parameter: 'response_format'", AIErrorCodes.UnsupportedResponseFormat, false)]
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
        var error = await Assert.ThrowsAnyAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(Provider, error.Provider);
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

    [Theory]
    [InlineData("""{"code":"unsupported_response_format"}""", AIErrorCodes.UnsupportedResponseFormat)]
    [InlineData("""{"code":"unsupported_parameter","param":"response_format"}""", AIErrorCodes.UnsupportedResponseFormat)]
    [InlineData("""{"code":"unknown_parameter","param":"response_format.json_schema.strict","message":"unsupported response_format"}""", AIErrorCodes.InvalidRequest)]
    [InlineData("""{"code":"invalid_json_schema","param":"response_format","message":"unsupported response_format"}""", AIErrorCodes.InvalidRequest)]
    [InlineData("""{"code":"unsupported_response_format","param":["response_format"]}""", AIErrorCodes.UnsupportedResponseFormat)]
    public async Task C08_StructuredErrorIdentifiesTheUnsupportedParameter(string errorJson, string expected)
    {
        var transport = new Transport(_ => Json(400, $$"""{"error":{{errorJson}}}"""));
        using var host = Host(transport, retries: 2);

        var error = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));

        Assert.Equal(expected, error.ErrorCode);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S01_S05_FragmentedUtf8AndTrailingUsage()
    {
        var transport = new Transport(_ => Sse(StreamBody));
        var reporter = new FailingReporter();
        using var host = Host(transport, reporter: reporter);
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks);
        var expected = ExpectedBody("default-model");
        expected["stream"] = true;
        expected["stream_options"] = new
        {
            include_usage = true
        };
        AssertRequest(transport, expected);
        AssertCompleted(chunks);
        Assert.All(chunks, chunk => Assert.Equal((Provider, "default-model", "req-7"),
            (chunk.AdditionalProperties![AIChatMetadata.Provider] as string, chunk.ModelId, chunk.AdditionalProperties[AIChatMetadata.ProviderRequestId] as string)));
        Assert.Equal(3, Assert.Single(reporter.Records).TotalTokens);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task C08_S04_ExplicitRefusalNeverExposesTheRefusedAnswer(bool streaming, bool filtered)
    {
        var body = filtered
            ? """{"choices":[{"message":{"content":"partial"},"finish_reason":"content_filter"}]}"""
            : """{"choices":[{"message":{"content":"partial","refusal":"private"},"finish_reason":"stop"}]}""";
        var transport = new Transport(_ => streaming
            ? Sse(Delta + "\n" + "data: " + body.Replace("message", "delta") + "\n" + Done)
            : Json(200, body));
        using var host = Host(transport, retries: 2);
        var chunks = new List<ChatResponseUpdate>();
        var error = await Assert.ThrowsAsync<AIContentSafetyException>(() =>
            streaming ? ReadStream(host, chunks) : Complete(host));
        Assert.Equal(Provider, error.Provider);
        Assert.Equal(("req-7", 200, false), (error.ProviderRequestId, error.StatusCode, error.IsTransient));
        Assert.DoesNotContain("private", error.ToString());
        Assert.Equal(streaming ? "好" : "", string.Concat(chunks.Select(c => c.Text)));
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S01_DuplicateFinishAndUsageProduceOneChargeAndKeepTheBodyId()
    {
        const string finish = """data: {"choices":[{"delta":{},"finish_reason":"stop"}]}""";
        const string usage = """data: {"choices":[],"usage":{"prompt_tokens":2,"completion_tokens":1,"total_tokens":3}}""";
        var body = string.Join("\n", Delta.Replace("{\"choices\"", "{\"id\":\"body\",\"choices\""),
            finish, finish, usage, usage, Done);
        var transport = new Transport(_ => Sse(body)) { RequestId = null };
        var reporter = new FailingReporter();
        using var host = Host(transport, reporter: reporter);
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks);

        AssertCompleted(chunks);
        Assert.All(chunks, update =>
        {
            Assert.Equal("body", update.ResponseId);
            Assert.Equal("body", update.AdditionalProperties![AIChatMetadata.ProviderRequestId]);
        });
        Assert.Equal(3, Assert.Single(reporter.Records).TotalTokens);
    }

    [Theory]
    [InlineData("""{"choices":[{"finish_reason":"length"}]}""")]
    [InlineData("""{"choices":[],"usage":{"prompt_tokens":2,"completion_tokens":2,"total_tokens":4}}""")]
    public async Task S01_ConflictingCompletionEvidenceFailsWithoutReplay(string conflict)
    {
        var body = StreamBody.Replace(Done, $"data: {conflict}\n\n{Done}");
        var transport = new Transport(_ => Sse(body));
        using var host = Host(transport, retries: 2);
        var chunks = new List<ChatResponseUpdate>();
        var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, chunks));
        Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
        Assert.Equal("好", string.Concat(chunks.Select(c => c.Text)));
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S05_OverflowInTrailingUsageCannotCompleteOrReplay()
    {
        var body = StreamBody.Replace("\"total_tokens\":3", "\"total_tokens\":2147483648");
        var transport = new Transport(_ => Sse(body));
        using var host = Host(transport, retries: 2);
        var chunks = new List<ChatResponseUpdate>();
        await Assert.ThrowsAnyAsync<JsonException>(() => ReadStream(host, chunks));
        Assert.Equal("好", string.Concat(chunks.Select(c => c.Text)));
        Assert.DoesNotContain(chunks, chunk => chunk.FinishReason.HasValue);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(Done, "stop")]
    [InlineData("data: {\"choices\":[{\"finish_reason\":\"length\"}]}", "length")]
    public async Task S02_EitherCompletionSignalSuffices(string body, string reason)
    {
        var transport = new Transport(_ => Sse(body));
        using var host = Host(transport);
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks);
        Assert.Equal(reason, Assert.Single(chunks.Where(c => c.FinishReason.HasValue).Select(c => c.FinishReason?.Value).Distinct()));
        Assert.Empty(chunks.SelectMany(c => c.Contents).OfType<UsageContent>());
        Assert.All(chunks, c => Assert.Empty(c.Text));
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
        var chunks = new List<ChatResponseUpdate>();
        var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, chunks));
        Assert.Equal(code, error.ErrorCode);
        Assert.False(error.IsTransient);
        Assert.Equal(Provider, error.Provider);
        Assert.Equal("req-7", error.ProviderRequestId);
        Assert.Equal(delivered, string.Concat(chunks.Select(c => c.Text)));
        Assert.DoesNotContain(chunks, c => c.FinishReason.HasValue);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S04_T05_ErrorAfterFinishReasonInvalidatesTheStream()
    {
        const string body = Delta + "\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: {\"error\":{}}\n\n" + Done;
        var transport = new Transport(_ => Sse(body));
        var reporter = new FailingReporter();
        using var host = Host(transport, retries: 2, reporter: reporter);
        var chunks = new List<ChatResponseUpdate>();

        var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, chunks));

        Assert.Equal(AIErrorCodes.ProviderUnavailable, error.ErrorCode);
        Assert.Equal("好", string.Concat(chunks.Select(c => c.Text)));
        Assert.False(Assert.Single(reporter.Records).Succeeded);
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task S05_MalformedJsonRetainsParserFailure()
    {
        var transport = new Transport(_ => Sse("data: {\n\n" + Done));
        using var host = Host(transport, retries: 2);
        await Assert.ThrowsAnyAsync<JsonException>(() => ReadStream(host, []));
        Assert.Single(transport.Calls);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task T04_T06_WaitingCallsUseIndependentInputSnapshots()
    {
        var stalled = new PausingStream();
        var transport = new Transport(n => n == 1 ? Sse(stalled) : Json(200, Success));
        using var host = Host(transport);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var stream = ReadStream(host, [], token: stop.Token);
        await stalled.Started.Task.WaitAsync(deadline.Token);

        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var queued = Complete(host, token: canceled.Token);
        Assert.False(queued.IsCompleted);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);

        var options = new ChatOptions { ModelId = "first", Temperature = 0.3f };
        var messages = Messages;
        var client = host.GetRequiredService<IChatClient>();
        var waiting = client.GetResponseAsync(messages, options, deadline.Token);
        options.ModelId = "second";
        options.Temperature = null;
        messages[1] = new ChatMessage(ChatRole.User, "changed");
        Assert.Single(transport.Calls);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream);
        await waiting;
        await client.GetResponseAsync(messages, options, deadline.Token);

        Assert.Equal(3, transport.Calls.Count);
        var first = JsonSerializer.Deserialize<JsonElement>(transport.Calls[1].Body);
        var second = JsonSerializer.Deserialize<JsonElement>(transport.Calls[2].Body);
        Assert.Equal("first", first.GetProperty("model").GetString());
        Assert.Equal(0.3, first.GetProperty("temperature").GetDouble());
        Assert.Equal("题", first.GetProperty("messages")[1].GetProperty("content").GetString());
        Assert.Equal("second", second.GetProperty("model").GetString());
        Assert.False(second.TryGetProperty("temperature", out _));
        Assert.Equal("changed", second.GetProperty("messages")[1].GetProperty("content").GetString());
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
            var chunks = new List<ChatResponseUpdate>();
            if (over)
            {
                var error = await Assert.ThrowsAsync<AIProviderException>(() => ReadStream(host, chunks));
                Assert.Equal(AIErrorCodes.ResponseInvalid, error.ErrorCode);
                Assert.Empty(chunks);
            }
            else
            {
                await ReadStream(host, chunks);
                Assert.Contains(chunks, c => c.FinishReason == ChatFinishReason.Stop);
            }
            Assert.True(transport.Disposed);
        }
    }

    [Fact]
    public async Task T03_SingleLargeDataLineCanSpanMultipleSdkReads()
    {
        var text = new string('好', 20000) + "🌍";
        var line = Delta.Replace("好", text);
        var source = new MemoryStream(Encoding.UTF8.GetBytes(line + "\r" + Done));
        var transport = new Transport(_ => Sse(source));
        using var host = Host(transport, maxLine: line.Length);
        var chunks = new List<ChatResponseUpdate>();
        await ReadStream(host, chunks);
        Assert.Equal(text, string.Concat(chunks.Select(c => c.Text)));
        Assert.Contains(chunks, c => c.FinishReason == ChatFinishReason.Stop);
        Assert.False(source.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S06_DisposeFailureCannotHideAnEarlierFailureOrHoldTheSlot(bool earlyExit)
    {
        var first = Sse(Delta + "\n" + """data: {"error":{}}""");
        var cleanup = new InvalidOperationException("response cleanup failed");
        first.DisposeError = cleanup;
        var transport = new Transport(n => n == 1 ? first : Json(200, Success));
        using var host = Host(transport);
        var stream = host.GetRequiredService<IChatClient>().GetStreamingResponseAsync(Messages).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("好", stream.Current.Text);
        if (earlyExit)
        {
            Assert.Same(cleanup, await Assert.ThrowsAsync<InvalidOperationException>(() => stream.DisposeAsync().AsTask()));
        }
        else
        {
            var error = await Assert.ThrowsAsync<AIProviderException>(() => stream.MoveNextAsync().AsTask());
            Assert.Equal(AIErrorCodes.ProviderUnavailable, error.ErrorCode);
            await stream.DisposeAsync();
        }

        Assert.True(first.Disposed);
        Assert.Equal("好", (await Complete(host).WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(2, transport.Calls.Count);
    }

    protected static Dictionary<string, object> ExpectedBody(string model) => new()
    {
        ["model"] = model,
        ["messages"] = Messages.Select(m => new { role = m.Role.Value, content = m.Text }),
        ["stream"] = false
    };

    private void AssertRequest(Transport transport, Dictionary<string, object> expected, bool custom = false)
    {
        var call = Assert.Single(transport.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        AssertTarget(call, custom);
        Assert.Equal("test", call.Route);
        Assert.Equal("application/json", call.MediaType);
        AssertBody(call.Body, expected);
        Assert.True(transport.Disposed);
    }

    protected void AssertBody(string body, Dictionary<string, object> expected)
    {
        var actual = JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal((bool)expected["stream"], actual.TryGetProperty("stream", out var stream) && stream.GetBoolean());
        foreach (var field in new[] { "model", "messages", "temperature", "top_p", "response_format", "stream_options" })
        {
            if (expected.TryGetValue(field, out var value))
            {
                Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(value), actual.GetProperty(field)), field);
            }
            else if (field == "response_format" && actual.TryGetProperty(field, out var format))
            {
                Assert.Equal("text", format.GetProperty("type").GetString());
            }
            else
            {
                Assert.False(actual.TryGetProperty(field, out _), field);
            }
        }

        AssertLimit(actual, expected.TryGetValue("max_tokens", out var limit) ? (int)limit : null);
    }

    private void AssertLimit(JsonElement request, int? expected)
    {
        var limits = request.EnumerateObject().Where(p => p.Name is "max_tokens" or "max_completion_tokens" or "max_output_tokens");
        if (expected.HasValue)
        {
            var limit = Assert.Single(limits);
            Assert.Equal(maxTokenParameter, limit.Name);
            Assert.Equal(expected.Value, limit.Value.GetInt32());
        }
        else
        {
            Assert.Empty(limits);
        }
    }
}
