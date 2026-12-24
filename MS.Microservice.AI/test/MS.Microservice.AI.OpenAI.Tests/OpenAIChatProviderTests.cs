using Microsoft.Extensions.AI;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.OpenAI.Tests;

public sealed class OpenAIChatProviderTests
{
    [Fact]
    public async Task GetResponseAsync_ShouldSendChatCompletionRequest_AndParseUsage()
    {
        var handler = new SequenceHttpMessageHandler(
            _ => CreateJsonResponse(
                HttpStatusCode.OK,
                """
                {
                  "id": "chatcmpl-1",
                  "model": "gpt-4.1-mini",
                  "choices": [
                    {
                      "message": { "content": "hello world" },
                      "finish_reason": "stop"
                    }
                  ],
                  "usage": {
                    "prompt_tokens": 12,
                    "completion_tokens": 8,
                    "total_tokens": 20
                  }
                }
                """));

        var provider = CreateProvider(handler);

        var response = await provider.GetResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions());

        response.Text.Should().Be("hello world");
        response.Usage!.InputTokenCount.Should().Be(12);
        response.Usage!.OutputTokenCount.Should().Be(8);
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].RequestUri!.ToString().Should().Be("https://api.openai.com/v1/chat/completions");
        handler.Requests[0].Headers.Authorization!.Parameter.Should().Be("openai-key");
        var body = await handler.Requests[0].Content!.ReadAsStringAsync();
        var request = JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal("gpt-4.1-mini", request.GetProperty("model").GetString());
        Assert.False(request.TryGetProperty("stream", out var stream) && stream.GetBoolean());
    }

    [Fact]
    public async Task GetResponseAsync_ShouldRetryOnRateLimit_AndEventuallySucceed()
    {
        var handler = new SequenceHttpMessageHandler(
            _ => CreateJsonResponse(
                HttpStatusCode.TooManyRequests,
                """
                {
                  "error": {
                    "message": "Too many requests",
                    "code": "rate_limit_reached"
                  }
                }
                """,
                retryAfterSeconds: 0),
            _ => CreateJsonResponse(
                HttpStatusCode.OK,
                """
                {
                  "id": "chatcmpl-2",
                  "model": "gpt-4.1-mini",
                  "choices": [
                    {
                      "message": { "content": "retry success" },
                      "finish_reason": "stop"
                    }
                  ],
                  "usage": {
                    "prompt_tokens": 10,
                    "completion_tokens": 3,
                    "total_tokens": 13
                  }
                }
                """));

        var provider = CreateProvider(handler);

        var response = await provider.GetResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions());

        response.Text.Should().Be("retry success");
        handler.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetResponseAsync_ShouldWrapAuthenticationFailures()
    {
        var handler = new SequenceHttpMessageHandler(
            _ => CreateJsonResponse(
                HttpStatusCode.Unauthorized,
                """
                {
                  "error": {
                    "message": "Incorrect API key provided.",
                    "code": "invalid_api_key"
                  }
                }
                """));

        var provider = CreateProvider(handler);

        Func<Task> action = async () => await provider.GetResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions());

        var exception = await action.Should().ThrowAsync<AIProviderException>();
        exception.Which.ErrorCode.Should().Be(AIErrorCodes.ProviderAuthenticationFailed);
        exception.Which.Provider.Should().Be(OpenAIProviderDefaults.ProviderName);
    }

    [Fact]
    public async Task GetResponseAsync_ShouldSendStrictJsonSchemaResponseFormat()
    {
        var handler = new SequenceHttpMessageHandler(
            _ => CreateJsonResponse(
                HttpStatusCode.OK,
                """
                {
                  "id": "chatcmpl-schema",
                  "model": "gpt-4.1-mini",
                  "choices": [{ "message": { "content": "{\"answer\":\"ok\"}" }, "finish_reason": "stop" }],
                  "usage": { "prompt_tokens": 2, "completion_tokens": 2, "total_tokens": 4 }
                }
                """));
        var provider = CreateProvider(handler);
        using var schema = JsonDocument.Parse(
            """{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"],"additionalProperties":false}""");
        var request = CreateOptions();
        request.ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement, "answer_v1");

        await provider.GetResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], request);

        var body = await handler.Requests[0].Content!.ReadAsStringAsync();
        using var payload = JsonDocument.Parse(body);
        var responseFormat = payload.RootElement.GetProperty("response_format");
        responseFormat.GetProperty("type").GetString().Should().Be("json_schema");
        responseFormat.GetProperty("json_schema").GetProperty("name").GetString().Should().Be("answer_v1");
        responseFormat.GetProperty("json_schema").GetProperty("strict").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task GetResponseAsync_ShouldClassifyUnsupportedResponseFormat()
    {
        var handler = new SequenceHttpMessageHandler(
            _ => CreateJsonResponse(
                HttpStatusCode.BadRequest,
                """
                {
                  "error": {
                    "message": "response_format type json_schema is not supported",
                    "code": "invalid_request_error"
                  }
                }
                """));
        var provider = CreateProvider(handler);
        var request = CreateOptions();
        request.ResponseFormat = ChatResponseFormat.Json;

        Func<Task> action = async () =>
            await provider.GetResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], request);

        var exception = await action.Should().ThrowAsync<AIProviderException>();
        exception.Which.ErrorCode.Should().Be(AIErrorCodes.UnsupportedResponseFormat);
    }

    [Fact]
    public async Task StreamAsync_ShouldPreserveOrderedTextAndTrailingUsage()
    {
        var handler = new SequenceHttpMessageHandler(
            _ => CreateSseResponse(
                """
                data: {"id":"chatcmpl-3","model":"gpt-4.1-mini","choices":[{"delta":{"content":"hello "},"finish_reason":null}]}

                data: {"id":"chatcmpl-3","model":"gpt-4.1-mini","choices":[{"delta":{"content":"stream"},"finish_reason":"stop"}]}

                data: {"id":"chatcmpl-3","model":"gpt-4.1-mini","choices":[],"usage":{"prompt_tokens":5,"completion_tokens":2,"total_tokens":7}}

                data: [DONE]
                """));

        var provider = CreateProvider(handler);
        var chunks = new List<ChatResponseUpdate>();

        await foreach (var chunk in provider.GetStreamingResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions()))
        {
            chunks.Add(chunk);
        }

        Assert.Equal("hello stream", string.Concat(chunks.Select(c => c.Text)));
        Assert.Equal(ChatFinishReason.Stop, Assert.Single(chunks.Where(c => c.FinishReason.HasValue).Select(c => c.FinishReason).Distinct()));
        Assert.Equal(7, Assert.Single(chunks.SelectMany(c => c.Contents).OfType<UsageContent>()).Details.TotalTokenCount);
        handler.Requests[0].Headers.Accept.Should().Contain(header => header.MediaType == "text/event-stream");
    }

    [Fact]
    public void Validate_WhenOpenAIIsNotReferenced_ShouldSucceed()
    {
        var result = new OpenAIOptionsValidator().Validate(null, new AIOptions
        {
            DefaultProvider = "Qwen",
        });

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_WhenOpenAIUsesFallbackBaseAddress_ShouldSucceed()
    {
        var options = new AIOptions
        {
            DefaultProvider = OpenAIProviderDefaults.ProviderName,
        };
        options.Providers.Add(OpenAIProviderDefaults.ProviderName, new AIProviderRegistrationOptions
        {
            ApiKey = "openai-key",
        });

        var result = new OpenAIOptionsValidator().Validate(null, options);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_WhenOpenAIIsReferencedButInvalid_ShouldReturnFailures()
    {
        var options = new AIOptions
        {
            DefaultProvider = OpenAIProviderDefaults.ProviderName,
        };
        options.Providers.Add(OpenAIProviderDefaults.ProviderName, new AIProviderRegistrationOptions
        {
            Enabled = false,
            ApiKey = string.Empty,
            BaseAddress = "not-a-uri",
        });

        var result = new OpenAIOptionsValidator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.Failures.Should().Contain($"AI:Providers:{OpenAIProviderDefaults.ProviderName}:Enabled must be true when the provider is in use.");
        result.Failures.Should().Contain($"AI:Providers:{OpenAIProviderDefaults.ProviderName}:ApiKey is required.");
        result.Failures.Should().Contain($"AI:Providers:{OpenAIProviderDefaults.ProviderName}:BaseAddress must be a valid absolute URI.");
    }

    private static IAIChatProvider CreateProvider(SequenceHttpMessageHandler handler)
    {
        var options = new AIOptions();
        options.Providers.Add(OpenAIProviderDefaults.ProviderName, new AIProviderRegistrationOptions
        {
            ApiKey = "openai-key",
            BaseAddress = OpenAIProviderDefaults.DefaultBaseAddress,
            TimeoutSeconds = 10,
            MaxRetryAttempts = 1,
            ConcurrencyLimit = 2,
        });

        return new OpenAIChatProvider(
            new TestHttpClientFactory(handler),
            Options.Create(options),
            new AIProviderConcurrency(Options.Create(options)),
            TimeProvider.System,
            NullLogger<OpenAIChatProvider>.Instance);
    }

    private static AIResolvedModel CreateResolvedModel()
    {
        return new AIResolvedModel
        {
            Provider = OpenAIProviderDefaults.ProviderName,
            Model = "gpt-4.1-mini",
            Scenario = "Default",
            Timeout = TimeSpan.FromSeconds(10),
            MaxRetryAttempts = 1,
            Temperature = 0.1,
        };
    }

    [Theory]
    [InlineData("""{"error":{"message":"private upstream details"},"choices":[{"message":{"content":"partial"}}]}""")]
    [InlineData("""{"choices":[{"error":{"code":502},"message":{"content":"partial"}}]}""")]
    [InlineData("""{"choices":[{"finish_reason":"error","message":{"content":"partial"}}]}""")]
    public async Task GenerationFailureInSuccessfulHttpBodyDoesNotReturnPartialAnswer(string body)
    {
        var handler = new SequenceHttpMessageHandler(_ => CreateJsonResponse(HttpStatusCode.OK, body));
        var provider = CreateProvider(handler);
        var failure = await Assert.ThrowsAsync<AIProviderException>(async () =>
            await provider.GetResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions()));

        Assert.Equal(AIErrorCodes.ProviderUnavailable, failure.ErrorCode);
        Assert.Equal(200, failure.StatusCode);
        Assert.False(failure.IsTransient);
        Assert.Equal("openai-request-id", failure.ProviderRequestId);
        Assert.Equal("req-openai-1", failure.RequestId);
        Assert.DoesNotContain("private upstream details", failure.ToString());
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("""{"error":{"message":"private upstream details"}}""")]
    [InlineData("""{"choices":[{"delta":{"content":"invalid fragment"},"error":{"code":502}}]}""")]
    [InlineData("""{"choices":[{"delta":{},"finish_reason":"error"}]}""")]
    public async Task GenerationFailureInStreamStopsAfterPreviouslyDeliveredText(string errorFrame)
    {
        var body = "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"}}]}\n\n" +
            $"data: {errorFrame}\n\ndata: [DONE]\n\n";
        var handler = new SequenceHttpMessageHandler(_ => CreateSseResponse(body));
        var provider = CreateProvider(handler);
        var chunks = new List<ChatResponseUpdate>();
        var failure = await Assert.ThrowsAsync<AIProviderException>(async () =>
        {
            await foreach (var chunk in provider.GetStreamingResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions()))
            {
                chunks.Add(chunk);
            }
        });

        Assert.Equal("hello", string.Concat(chunks.Select(c => c.Text)));
        Assert.DoesNotContain(chunks, c => c.FinishReason.HasValue);
        Assert.Equal(AIErrorCodes.ProviderUnavailable, failure.ErrorCode);
        Assert.Equal(200, failure.StatusCode);
        Assert.Equal("openai-stream-id", failure.ProviderRequestId);
        Assert.DoesNotContain("private upstream details", failure.ToString());
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData(": keep-alive\n\n")]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\n")]
    public async Task StreamTruncationIsNotACompletedResponse(string body)
    {
        var handler = new SequenceHttpMessageHandler(_ => CreateSseResponse(body));
        var provider = CreateProvider(handler);
        var chunks = new List<ChatResponseUpdate>();
        await Assert.ThrowsAsync<AIProviderException>(async () =>
        {
            await foreach (var chunk in provider.GetStreamingResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions()))
            {
                chunks.Add(chunk);
            }
        });
        Assert.DoesNotContain(chunks, chunk => chunk.FinishReason.HasValue);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("data: [DONE]\n\n")]
    [InlineData("data: {\"error\":null,\"choices\":[{\"error\":null,\"finish_reason\":\"length\"}]}\n\n")]
    [InlineData("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n")]
    public async Task ExplicitCompletionSignalsAreAccepted(string body)
    {
        var provider = CreateProvider(new SequenceHttpMessageHandler(_ => CreateSseResponse(body)));
        var chunks = new List<ChatResponseUpdate>();
        await foreach (var chunk in provider.GetStreamingResponseAsync(CreateResolvedModel(), [new(ChatRole.User, "hello")], CreateOptions()))
        {
            chunks.Add(chunk);
        }

        Assert.Contains(chunks, c => c.FinishReason.HasValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledBodyHonorsTimeoutAndCallerCancellation(bool callerCancels)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new StalledStream(started);
        var handler = new SequenceHttpMessageHandler(_ => new(HttpStatusCode.OK) { Content = new StreamContent(stalled) });
        var provider = CreateProvider(handler);
        using var cancellation = new CancellationTokenSource();
        var model = CreateResolvedModel() with
        {
            Timeout = TimeSpan.FromMilliseconds(callerCancels ? 10000 : 200)
        };
        var enumeration = provider.GetStreamingResponseAsync(model, [new(ChatRole.User, "hello")], CreateOptions(), cancellation.Token).GetAsyncEnumerator();
        await using (enumeration)
        {
            var call = enumeration.MoveNextAsync().AsTask();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (callerCancels)
            {
                cancellation.Cancel();
            }

            if (callerCancels)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            }
            else
            {
                await Assert.ThrowsAsync<AITimeoutException>(() => call);
            }
        }
        Assert.True(stalled.Disposed);
        Assert.Single(handler.Requests);
    }

    private sealed class StalledStream(TaskCompletionSource started) : MemoryStream
    {
        public bool Disposed
        {
            get; private set;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
    private static AIChatOptions CreateOptions()
    {
        return new AIChatOptions
        {
            RequestId = "req-openai-1",
        };
    }

    private static HttpResponseMessage CreateJsonResponse(HttpStatusCode statusCode, string body, int? retryAfterSeconds = null)
    {
        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        if (retryAfterSeconds is not null)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds.Value));
        }

        response.Headers.TryAddWithoutValidation("x-request-id", "openai-request-id");
        return response;
    }

    private static HttpResponseMessage CreateSseResponse(string body)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
        };
        response.Headers.TryAddWithoutValidation("x-request-id", "openai-stream-id");
        return response;
    }

    private sealed class TestHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpClient _client;

        public TestHttpClientFactory(HttpMessageHandler handler)
        {
            _client = new HttpClient(handler, disposeHandler: false);
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class SequenceHttpMessageHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses;

        public SequenceHttpMessageHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
        {
            _responses = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>(responses);
        }

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(CloneRequest(request));
            var responseFactory = _responses.Count > 0
                ? _responses.Dequeue()
                : throw new InvalidOperationException("No response configured for the test request.");
            return Task.FromResult(responseFactory(request));
        }

        private static HttpRequestMessage CloneRequest(HttpRequestMessage request)
        {
            var clone = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
            {
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            if (request.Content is not null)
            {
                var body = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                clone.Content = new StringContent(body, Encoding.UTF8, request.Content.Headers.ContentType?.MediaType);
            }

            return clone;
        }
    }
}
