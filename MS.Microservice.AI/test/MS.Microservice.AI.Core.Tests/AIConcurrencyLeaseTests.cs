using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.AI.Core.Tests;

public sealed class AIConcurrencyLeaseTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private static readonly AIResolvedModel Model = new() { Provider = OpenAIProviderDefaults.ProviderName, Model = "test" };
    private static ChatMessage[] Messages => [new(ChatRole.User, "hello")];
    private const string ChatJson = """{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""";
    private const string StreamText = "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n";

    [Theory]
    [InlineData("chat")]
    [InlineData("stream")]
    [InlineData("media")]
    public async Task FailureAfterAcquiringSlotBeforeRequestStillReleasesSlot(string path)
    {
        var clock = new FailFirstTimestamp();
        using var handler = new ResponseHandler(_ => path == "media"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([42]) }
            : Response(path == "stream"));
        using var host = CreateHost(handler, clock);

        async Task Invoke(CancellationToken token)
        {
            if (path == "media")
            {
                var speech = host.GetRequiredService<IAITtsProvider>();
                var model = Model with
                {
                    Capability = AICapability.Tts,
                    Voice = "alloy"
                };
                var result = await speech.SynthesizeAsync(model, new AITtsRequest { Input = "hello" }, token);
                Assert.Equal(42, Assert.Single(result.Audio.Content));
                return;
            }

            var chat = host.GetRequiredService<IAIChatProvider>();
            if (path == "chat")
            {
                Assert.Equal("ok", (await chat.GetResponseAsync(Model, Messages, new(), token)).Text);
            }
            else
            {
                var chunks = new List<ChatResponseUpdate>();
                await foreach (var chunk in chat.GetStreamingResponseAsync(Model, Messages, new(), token))
                {
                    chunks.Add(chunk);
                }

                Assert.Equal("ok", chunks[0].Text);
                Assert.True(chunks[^1].FinishReason.HasValue);
            }
        }

        Assert.Same(clock.Failure, await Assert.ThrowsAsync<InvalidOperationException>(() => Invoke(default)));
        Assert.Equal(0, handler.Calls);
        using var deadline = new CancellationTokenSource(TestTimeout);
        await Invoke(deadline.Token);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task S06_ProviderFailureTakesPrecedenceOverResponseDisposal(HttpStatusCode status, bool streaming)
    {
        var cleanup = new InvalidOperationException("response disposal failed");
        using var handler = new ResponseHandler(call => call == 1
            ? new ThrowingResponse(cleanup)
            {
                StatusCode = status,
                Content = streaming && status == HttpStatusCode.OK
                    ? new StringContent("data: {\"error\":{}}\n\n", Encoding.UTF8, "text/event-stream")
                    : new StringContent("{\"error\":{}}", Encoding.UTF8, "application/json")
            }
            : Response());
        using var host = CreateHost(handler);
        var provider = host.GetRequiredService<IAIChatProvider>();
        using var deadline = new CancellationTokenSource(TestTimeout);
        AIProviderException error;
        if (streaming)
        {
            await using var stream = provider.GetStreamingResponseAsync(Model, Messages, new(), deadline.Token).GetAsyncEnumerator();
            error = await Assert.ThrowsAsync<AIProviderException>(() => stream.MoveNextAsync().AsTask());
        }
        else
        {
            error = await Assert.ThrowsAsync<AIProviderException>(() => provider.GetResponseAsync(Model, Messages, new(), deadline.Token).AsTask());
        }
        Assert.Equal(AIErrorCodes.ProviderUnavailable, error.ErrorCode);
        Assert.Equal((int)status, error.StatusCode);

        Assert.Equal("ok", (await provider.GetResponseAsync(Model, Messages, new(), deadline.Token)).Text);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task StreamDisposalFailureStillReleasesSlotForNextRequest()
    {
        var failure = new InvalidOperationException("response disposal failed");
        using var handler = new ResponseHandler(call => call == 1
            ? new ThrowingResponse(failure) { Content = new StringContent(StreamText, Encoding.UTF8, "text/event-stream") }
            : Response());
        using var host = CreateHost(handler);
        var provider = host.GetRequiredService<IAIChatProvider>();
        using var deadline = new CancellationTokenSource(TestTimeout);
        var stream = provider.GetStreamingResponseAsync(Model, Messages, new(), deadline.Token).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => stream.DisposeAsync().AsTask()));

        Assert.Equal("ok", (await provider.GetResponseAsync(Model, Messages, new(), deadline.Token)).Text);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task StreamHoldsSlotUntilDisposedAndCanceledWaiterDoesNotReleaseIt()
    {
        using var handler = new ResponseHandler(call => Response(streaming: call == 1));
        using var host = CreateHost(handler);
        var provider = host.GetRequiredService<IAIChatProvider>();
        using var deadline = new CancellationTokenSource(TestTimeout);
        await using var stream = provider.GetStreamingResponseAsync(Model, Messages, new(), deadline.Token).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());

        using var canceledWaiter = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var waiting = provider.GetResponseAsync(Model, Messages, new(), canceledWaiter.Token).AsTask();
        Assert.False(waiting.IsCompleted);
        canceledWaiter.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        var next = provider.GetResponseAsync(Model, Messages, new(), deadline.Token).AsTask();
        Assert.False(next.IsCompleted);
        Assert.Equal(1, handler.Calls);

        await stream.DisposeAsync();
        Assert.Equal("ok", (await next).Text);
        Assert.Equal(2, handler.Calls);
    }

    private static HttpResponseMessage Response(bool streaming = false)
        => new(HttpStatusCode.OK)
        {
            Content = streaming
                ? new StringContent(StreamText, Encoding.UTF8, "text/event-stream")
                : new StringContent(ChatJson, Encoding.UTF8, "application/json")
        };

    private static ServiceProvider CreateHost(HttpMessageHandler handler, TimeProvider? clock = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Providers:OpenAI:ApiKey"] = "offline",
            ["AI:Providers:OpenAI:BaseAddress"] = "https://offline.invalid/v1/",
            ["AI:Providers:OpenAI:ConcurrencyLimit"] = "1"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton(clock ?? TimeProvider.System);
        services.AddMicroserviceAI(configuration).AddOpenAI();
        services.AddHttpClient(OpenAIProviderDefaults.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private sealed class ResponseHandler(Func<int, HttpResponseMessage> response) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(response(Interlocked.Increment(ref _calls)));
    }

    private sealed class FailFirstTimestamp : TimeProvider
    {
        private int _calls;
        public InvalidOperationException Failure { get; } = new("timestamp unavailable");
        public override long GetTimestamp()
            => Interlocked.Increment(ref _calls) == 1 ? throw Failure : base.GetTimestamp();
    }

    private sealed class ThrowingResponse(Exception failure) : HttpResponseMessage(HttpStatusCode.OK)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                throw failure;
            }
        }
    }
}
