using Microsoft.Extensions.AI;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using Xunit;

namespace MS.Microservice.AI.Tests;

public abstract class ChatTransportTestsBase(string provider)
{
    protected string Provider => provider;
    protected abstract string SuccessBody
    {
        get;
    }
    protected abstract string StreamReply
    {
        get;
    }
    protected abstract string FirstDelta
    {
        get;
    }
    protected abstract void RegisterProvider(IServiceCollection services, Dictionary<string, string?> settings, bool custom);

    protected static ChatMessage[] Messages =>
        [new(ChatRole.System, "规则"), new(ChatRole.User, "题"), new(ChatRole.Assistant, "答"), new(ChatRole.User, "续")];

    protected static Task<ChatResponse> Complete(IServiceProvider services, ChatOptions? options = null,
        CancellationToken token = default) =>
        services.GetRequiredService<IChatClient>().GetResponseAsync(Messages, options, token);

    protected ServiceProvider Host(Transport transport, bool custom = false, int retries = 0,
        int? maxBytes = null, int? maxLine = null, int? timeout = null, string? temperature = null,
        IAICostReporter? reporter = null, bool circuit = false, bool reportCost = true)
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
            settings["AI:CostAccounting:Enabled"] = reportCost.ToString();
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
    [InlineData(429, 2)]
    [InlineData(503, 3)]
    public async Task T01_RetriesRebuildTheSameRequest(int status, int count)
    {
        var transport = new Transport(attempt =>
        {
            if (status == 429 && attempt == 2)
            {
                return Json(200, SuccessBody);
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
        var transport = new Transport(_ => Json(200, SuccessBody));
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
        var transport = new Transport(_ => Json(200, SuccessBody));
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
                return Sse(StreamReply);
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
                return Json(200, SuccessBody);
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

    [Fact]
    public async Task T05_CallerCancellationDoesNotOpenCircuitOrEnableDisabledReporter()
    {
        using var cancel = new CancellationTokenSource();
        var reporter = new FailingReporter();
        var transport = new Transport(attempt =>
        {
            if (attempt == 1)
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            }
            return Json(200, SuccessBody);
        });
        using var host = Host(transport, retries: 1, reporter: reporter, circuit: true, reportCost: false);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Complete(host, token: cancel.Token));
        Assert.Equal("好", (await Complete(host)).Text);
        Assert.Equal(2, transport.Calls.Count);
        Assert.Empty(reporter.Records);
    }

    protected sealed class FailingReporter : IAICostReporter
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
        var body = status == 200 ? SuccessBody : """{"error":{"message":"拒绝"}}""";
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task S06_T04_CancellationAndTimeoutReleaseTheSlot(bool cancel)
    {
        var stalled = new PausingStream(FirstDelta + "\n\n");
        var transport = new Transport(n => n == 1 ? Sse(stalled) : Json(200, SuccessBody));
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

    protected static async Task ReadStream(IServiceProvider host, List<ChatResponseUpdate> chunks, ChatOptions? request = null,
        CancellationToken token = default)
    {
        await foreach (var chunk in host.GetRequiredService<IChatClient>().GetStreamingResponseAsync(Messages, request, token))
        {
            chunks.Add(chunk);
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

    protected sealed class PausingStream(string prefix = "") : MemoryStream(Encoding.UTF8.GetBytes(prefix))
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

    protected sealed class Transport(Func<int, TrackedResponse> reply) : HttpMessageHandler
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
            var result = reply(Calls.Count);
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
