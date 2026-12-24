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
public abstract class ChatProtocolTestsBase(string provider)
{
    protected abstract void RegisterProvider(IServiceCollection services, Dictionary<string, string?> settings, bool custom);
    protected abstract void AssertTarget(Sent call, bool custom);

    [Fact]
    public async Task ProductionCallsUseSdkResponsesForBothOperations()
    {
        var transport = new Transport(index => index == 1 ? Json(200, Success) : Sse(StreamBody));
        using var host = Host(transport);
        using var http = host.GetRequiredService<IHttpClientFactory>().CreateClient($"MS.Microservice.AI.{provider}");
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
    protected static ChatMessage[] Messages =>
        [new(ChatRole.System, "规则"), new(ChatRole.User, "题"), new(ChatRole.Assistant, "答"), new(ChatRole.User, "续")];

    protected static Task<ChatResponse> Complete(IServiceProvider services, ChatOptions? options = null,
        CancellationToken token = default) =>
        services.GetRequiredService<IChatClient>().GetResponseAsync(Messages, options, token);

    protected ServiceProvider Host(Transport transport, bool custom = false, int retries = 0,
        int? maxBytes = null, int? maxLine = null, int? timeout = null, string? temperature = null,
        IAICostReporter? reporter = null, bool circuit = false)
    {
        var settings = new Dictionary<string, string?>
        {
            ["AI:DefaultProvider"] = provider,
            [$"AI:Providers:{provider}:Headers:X-Route"] = "test",
            [$"AI:Providers:{provider}:MaxRetryAttempts"] = retries.ToString(),
            [$"AI:Providers:{provider}:ConcurrencyLimit"] = "1",
            ["AI:Models:Chat:Default:Provider"] = provider,
            ["AI:Models:Chat:Default:Model"] = "default-model",
            ["AI:Models:Chat:Exam:Provider"] = provider,
            ["AI:Models:Chat:Exam:Model"] = "scenario-model"
        };
        if (temperature is not null)
        {
            settings["AI:Models:Chat:Default:Temperature"] = temperature;
        }
        if (maxBytes.HasValue)
        {
            settings[$"AI:Providers:{provider}:MaxResponseBytes"] = maxBytes.ToString();
            settings[$"AI:Providers:{provider}:MaxErrorResponseBytes"] = maxBytes.ToString();
        }
        if (maxLine.HasValue)
        {
            settings[$"AI:Providers:{provider}:MaxStreamLineCharacters"] = maxLine.ToString();
        }
        if (timeout.HasValue)
        {
            settings[$"AI:Providers:{provider}:TimeoutSeconds"] = timeout.ToString();
        }

        var services = new ServiceCollection();
        if (reporter is not null)
        {
            services.AddSingleton(reporter);
            settings["AI:RateLimiting:Enabled"] = (!circuit).ToString();
            settings["AI:RateLimiting:RequestsPerWindow"] = "1";
            settings["AI:CircuitBreaker:Enabled"] = circuit.ToString();
            settings["AI:CircuitBreaker:FailureThreshold"] = "1";
        }
        RegisterProvider(services, settings, custom);
        services.AddHttpClient($"MS.Microservice.AI.{provider}")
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
        Assert.Equal(provider, result.AdditionalProperties![AIChatMetadata.Provider]);
        Assert.Equal("req-7", result.AdditionalProperties![AIChatMetadata.ProviderRequestId]);
        Assert.Equal((2L, 1L, 3L), (result.Usage!.InputTokenCount, result.Usage.OutputTokenCount, result.Usage.TotalTokenCount));
    }

    [Theory]
    [InlineData("eXaM", null, "scenario-model")]
    [InlineData("missing", null, "default-model")]
    [InlineData("Exam", "override", "override")]
    public async Task C01_SelectsScenarioBeforeSending(string scenario, string? model, string expected)
    {
        var transport = new Transport();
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
        var transport = new Transport();
        using var host = Host(transport);
        var schema = JsonSerializer.Deserialize<JsonElement>(Schema);
        foreach (var format in new[] { ChatResponseFormat.ForJsonSchema(schema),
            ChatResponseFormat.ForJsonSchema(schema.GetProperty("required"), "name") })
        {
            await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, new ChatOptions { ResponseFormat = format }));
        }
        await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, new AIChatOptions { Provider = provider }));
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task C02_ConfiguredSamplingPreservesDoublePrecisionAtUpperBoundary()
    {
        var transport = new Transport();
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
        var transport = new Transport();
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
        var transport = new Transport();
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
        var transport = new Transport();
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
        Assert.Equal(provider, error.Provider);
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
        var error = await Assert.ThrowsAnyAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(provider, error.Provider);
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
        Assert.All(chunks, chunk => Assert.Equal((provider, "default-model", "req-7"),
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
        Assert.Equal(provider, error.Provider);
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
        Assert.Equal(provider, error.Provider);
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
            Assert.Equal("好", (await Complete(host)).Text);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));
            Assert.True(failure.IsTransient);
            Assert.Equal(503, failure.StatusCode);
        }
        Assert.Equal(count, transport.Calls.Count);
        Assert.All(transport.Calls, call => Assert.Equal(transport.Calls[0], call));
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task UnsupportedContentOrOptionsAreRejectedWithoutSending()
    {
        var transport = new Transport();
        using var host = Host(transport);
        foreach (var options in new ChatOptions[]
        {
            new() { Instructions = "system" },
            new() { Tools = [AIFunctionFactory.Create(() => 1, "test")] },
            new() { ConversationId = "untrusted" },
            new() { AdditionalProperties = new() { ["endpoint"] = "https://other.invalid" } },
            new() { RawRepresentationFactory = _ => throw new InvalidOperationException() },
            new AIChatOptions { Strict = false }
        })
        {
            await Assert.ThrowsAsync<AIConfigurationException>(() => Complete(host, options));
        }
        var client = host.GetRequiredService<IChatClient>();
        foreach (var message in new ChatMessage[]
        {
            new(ChatRole.User, [new TextContent("a"), new TextContent("b")]),
            new(ChatRole.User, [new UriContent(new Uri("https://media.invalid"), "image/png")]),
            new(ChatRole.Tool, "result"),
            new(ChatRole.User, "a") { AuthorName = "untrusted" }
        })
        {
            await Assert.ThrowsAsync<AIConfigurationException>(() => client.GetResponseAsync([message]));
        }
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task T01_T06_CallerCancellationBeforeDispatchNeverSends()
    {
        var transport = new Transport();
        using var host = Host(transport, retries: 2);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Complete(host, token: cancellation.Token));
        Assert.Empty(transport.Calls);
    }

    [Fact]
    public async Task T01_StreamRetriesOnlyTheHandshake()
    {
        var transport = new Transport(n =>
        {
            if (n > 1)
            {
                return Sse(StreamBody);
            }
            var busy = Json(429, "{}");
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return busy;
        });
        using var host = Host(transport, retries: 1);
        var chunks = new List<ChatResponseUpdate>();

        await ReadStream(host, chunks);

        AssertCompleted(chunks);
        Assert.Equal(2, transport.Calls.Count);
        Assert.Equal(transport.Calls[0], transport.Calls[1]);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task T01_CancellationDuringSendIsNotRetried()
    {
        using var cancellation = new CancellationTokenSource();
        var transport = new Transport(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        using var host = Host(transport, retries: 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Complete(host, token: cancellation.Token));

        Assert.Single(transport.Calls);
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task T05_OneReportPerLogicalCallAndNoSendsAfterRejection(bool circuit)
    {
        var reporter = new FailingReporter();
        var transport = new Transport(attempt =>
        {
            if (!circuit && attempt == 2)
            {
                return Json(200, Success);
            }
            var response = Json(circuit ? 503 : 429, "{}");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return response;
        });
        using var host = Host(transport, retries: 2, reporter: reporter, circuit: circuit);
        if (circuit)
        {
            var failure = await Assert.ThrowsAsync<AIProviderException>(() => Complete(host));
            Assert.Equal(503, failure.StatusCode);
        }
        else
        {
            Assert.Equal("好", (await Complete(host)).Text);
        }
        var denied = await Assert.ThrowsAnyAsync<AIProviderException>(() => Complete(host));
        Assert.Equal(circuit ? AIErrorCodes.CircuitOpen : AIErrorCodes.RateLimited, denied.ErrorCode);
        Assert.Equal(circuit ? 3 : 2, transport.Calls.Count);
        var record = Assert.Single(reporter.Records);
        Assert.Equal((provider, "default-model", !circuit, circuit ? 0 : 3),
            (record.Provider, record.Model, record.Succeeded, record.TotalTokens));
        Assert.True(transport.Disposed);
    }

    private sealed class FailingReporter : IAICostReporter
    {
        internal List<AICostRecord> Records { get; } = [];

        public ValueTask ReportAsync(AICostRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            throw new InvalidOperationException("offline reporter");
        }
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
        var error = await Assert.ThrowsAsync<AIRateLimitException>(() => Complete(host));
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
            Assert.Equal("好", (await Complete(host)).Text);
        }
        else
        {
            var error = await Assert.ThrowsAsync<AIProviderException>(() =>
                streaming ? ReadStream(host, []) : Complete(host));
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task S06_T04_CancellationAndTimeoutReleaseTheSlot(bool cancel)
    {
        var stalled = new PausingStream(Delta + "\n\n");
        var transport = new Transport(n => n == 1 ? Sse(stalled) : Json(200, Success));
        using var host = Host(transport, retries: 2, timeout: cancel ? 30 : 1);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using (var stream = host.GetRequiredService<IChatClient>()
            .GetStreamingResponseAsync(Messages, cancellationToken: cancellation.Token).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("好", stream.Current.Text);
            var next = stream.MoveNextAsync().AsTask();
            await stalled.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
            }
            else
            {
                await Assert.ThrowsAsync<AITimeoutException>(() => next);
            }
        }
        Assert.True(stalled.Disposed);
        Assert.Single(transport.Calls);
        Assert.Equal("好", (await Complete(host).WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(2, transport.Calls.Count);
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

    protected static async Task ReadStream(IServiceProvider host, List<ChatResponseUpdate> chunks, ChatOptions? request = null,
        CancellationToken token = default)
    {
        await foreach (var chunk in host.GetRequiredService<IChatClient>().GetStreamingResponseAsync(Messages, request, token))
        {
            chunks.Add(chunk);
        }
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

    protected static void AssertBody(string body, Dictionary<string, object> expected)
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

        var limits = actual.EnumerateObject().Where(p => p.Name is "max_tokens" or "max_completion_tokens").ToArray();
        Assert.False(actual.TryGetProperty("max_output_tokens", out _));
        if (expected.TryGetValue("max_tokens", out var limit))
        {
            Assert.Equal((int)limit, Assert.Single(limits).Value.GetInt32());
        }
        else
        {
            Assert.Empty(limits);
        }
    }

    protected static void AssertCompleted(List<ChatResponseUpdate> chunks)
    {
        Assert.Equal("好", string.Concat(chunks.Select(c => c.Text)));
        var reasons = chunks.Where(c => c.FinishReason.HasValue).Select(c => c.FinishReason).Distinct();
        Assert.Equal(ChatFinishReason.Stop, Assert.Single(reasons));
        var usage = Assert.Single(chunks.SelectMany(c => c.Contents).OfType<UsageContent>()).Details;
        Assert.Equal((2L, 1L, 3L), (usage.InputTokenCount, usage.OutputTokenCount, usage.TotalTokenCount));
    }

    protected static TrackedResponse Json(int status, string body) =>
        new((HttpStatusCode)status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    protected static TrackedResponse Sse(string body) => Sse(new FragmentedStream(Encoding.UTF8.GetBytes(body)));

    protected static TrackedResponse Sse(Stream source) => new(HttpStatusCode.OK)
    {
        Content = new StreamContent(source)
        {
            Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") }
        }
    };

    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }

    private sealed class PausingStream(string prefix = "") : MemoryStream(Encoding.UTF8.GetBytes(prefix))
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed => !CanRead;

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length)
            {
                return base.Read(buffer.Span);
            }
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    protected sealed record Sent(HttpMethod Method, string Url, string? Authorization, string? ApiKey,
        string Route, string? MediaType, string Body);

    protected sealed class TrackedResponse(HttpStatusCode code) : HttpResponseMessage(code)
    {
        internal bool Disposed
        {
            get; private set;
        }

        internal Exception? DisposeError
        {
            get; set;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
            if (DisposeError is not null)
            {
                throw DisposeError;
            }
        }
    }

    protected sealed class Transport(Func<int, TrackedResponse>? reply = null) : HttpMessageHandler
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
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("api-key", out var keys) ? Assert.Single(keys) : null,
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
