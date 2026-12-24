using Microsoft.Extensions.AI;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using Xunit;

namespace MS.Microservice.AI.Azure.Tests;

public sealed class AzureChatRoutingTests
{
    private const string ProviderPath = "Providers:Azure";
    private const string Primary = ProviderPath + ":Resources:primary";
    private const string Secondary = ProviderPath + ":Resources:secondary";
    private const string Chat = ProviderPath + ":Deployments:Chat";

    [Theory]
    [InlineData(null, "primary.openai.azure.com", "primary-key", "assistant-primary")]
    [InlineData(Chat + ":assistant:0:Enabled", "secondary.openai.azure.com", "secondary-key", "assistant-secondary")]
    [InlineData(Primary + ":Enabled", "secondary.openai.azure.com", "secondary-key", "assistant-secondary")]
    public async Task ScenarioUsesFirstEnabledDeploymentAndItsResourceCredentials(
        string? disabledSetting, string host, string apiKey, string deployment)
    {
        var settings = CreateSettings();
        if (disabledSetting is not null)
        {
            settings[disabledSetting] = "false";
        }

        using var handler = new RecordingHandler();
        using var services = BuildServices(settings, handler);
        var client = services.GetRequiredService<IChatClient>();

        var response = await client.GetResponseAsync("Hello");

        Assert.Equal("Azure", response.AdditionalProperties![AIChatMetadata.Provider]);
        Assert.Equal("hello", response.Text);
        Assert.Equal("assistant", response.ModelId);
        var sent = Assert.Single(handler.Requests);
        AssertTarget(sent, host, apiKey, deployment);
        Assert.Equal(64, sent.Body.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(sent.Body.TryGetProperty("max_tokens", out _));
    }

    [Fact]
    public async Task ExplicitModelSelectsItsDeploymentForStreaming()
    {
        const string events = """
            data: {"choices":[],"prompt_filter_results":[]}

            data: {"choices":[{"delta":{"content":"hello"}}]}

            data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

            data: {"choices":[],"usage":{"prompt_tokens":1,"completion_tokens":2,"total_tokens":3}}

            data: [DONE]

            """;

        using var handler = new RecordingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Headers = { { "apim-request-id", "azure-trace" } },
            Content = new StringContent(events, Encoding.UTF8, "text/event-stream"),
        });
        using var services = BuildServices(CreateSettings(), handler);
        var client = services.GetRequiredService<IChatClient>();
        var request = new AIChatOptions
        {
            Provider = "azure",
            ModelId = "reasoning",
            Scenario = "Default"
        };

        var chunks = new List<ChatResponseUpdate>();
        await foreach (var chunk in client.GetStreamingResponseAsync("Hello", request))
        {
            chunks.Add(chunk);
        }

        Assert.Collection(chunks,
            chunk => Assert.Equal("hello", chunk.Text),
            chunk =>
            {
                Assert.True(chunk.FinishReason.HasValue);
                Assert.Equal("stop", chunk.FinishReason?.Value);
                Assert.Equal(3, chunk.Contents.OfType<UsageContent>().Single().Details.TotalTokenCount);
            });
        Assert.All(chunks, chunk =>
        {
            Assert.Equal("reasoning", chunk.ModelId);
            Assert.Equal("azure-trace", chunk.AdditionalProperties![AIChatMetadata.ProviderRequestId]);
        });
        var sent = Assert.Single(handler.Requests);
        AssertTarget(sent, "secondary.openai.azure.com", "secondary-key", "reasoning-secondary");
        Assert.True(sent.Body.GetProperty("stream").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryKeepsOriginalDeploymentUntilTheNextCall(bool streaming)
    {
        var settings = CreateSettings();
        settings[ProviderPath + ":MaxRetryAttempts"] = "1";
        settings[Chat + ":assistant:0:MaxTokenParameter"] = "max_tokens";
        AzureResourceOptions primary = null!;
        var attempts = 0;
        using var handler = new RecordingHandler(() =>
        {
            if (++attempts == 1)
            {
                primary.Enabled = false;
                primary.ApiKey = "rotated-key";
                var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                busy.Headers.RetryAfter = new(TimeSpan.Zero);
                return busy;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = streaming && attempts == 2
                    ? new StringContent("data: [DONE]\n\n", Encoding.UTF8, "text/event-stream")
                    : new StringContent("""{"choices":[{"message":{"content":"ok"}}]}""", Encoding.UTF8, "application/json")
            };
        });
        using var services = BuildServices(settings, handler);
        primary = services.GetRequiredService<IOptions<AzureOptions>>().Value.Resources["primary"];
        var client = services.GetRequiredService<IChatClient>();

        if (streaming)
        {
            var updates = await client.GetStreamingResponseAsync("Hello").ToListAsync();
            Assert.Equal(ChatFinishReason.Stop, updates[^1].FinishReason);
        }
        else
        {
            Assert.Equal("ok", (await client.GetResponseAsync("Hello")).Text);
        }
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, sent =>
        {
            AssertTarget(sent, "primary.openai.azure.com", "primary-key", "assistant-primary");
            Assert.Equal(64, sent.Body.GetProperty("max_tokens").GetInt32());
            Assert.False(sent.Body.TryGetProperty("max_completion_tokens", out _));
            Assert.False(sent.Body.TryGetProperty("max_output_tokens", out _));
        });
        Assert.True(JsonElement.DeepEquals(handler.Requests[0].Body, handler.Requests[1].Body));

        await client.GetResponseAsync("Next");
        Assert.Equal(3, handler.Requests.Count);
        var next = handler.Requests[2];
        AssertTarget(next, "secondary.openai.azure.com", "secondary-key", "assistant-secondary");
        Assert.Equal(64, next.Body.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(next.Body.TryGetProperty("max_tokens", out _));
    }

    [Theory]
    [InlineData("ChatCompletions", """{"choices":[{"delta":{"content":"hello"}}]}""")]
    [InlineData("Responses", """{"type":"response.output_text.delta","delta":"hello"}""")]
    public async Task T04_StreamingChatKeepsTheAzureSlotAfterATtsWaiterCancels(string api, string delta)
    {
        var settings = CreateSettings();
        settings[Chat + ":assistant:0:Api"] = api;
        settings[ProviderPath + ":ConcurrencyLimit"] = "1";
        settings[ProviderPath + ":Deployments:Tts:voice:0:Resource"] = "secondary";
        settings[ProviderPath + ":Deployments:Tts:voice:0:Deployment"] = "speech";
        settings["Models:Tts:Default:Provider"] = "Azure";
        settings["Models:Tts:Default:Model"] = "voice";
        settings["Models:Tts:Default:Voice"] = "alloy";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var responses = new Queue<HttpResponseMessage>();
        responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: " + delta + "\n\n", Encoding.UTF8, "text/event-stream")
        });
        responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1]) { Headers = { ContentType = new("audio/mpeg") } }
        });
        using var handler = new RecordingHandler(responses.Dequeue);
        using var services = BuildServices(settings, handler);
        var tts = services.GetRequiredService<IAITtsClient>();
        var chat = services.GetRequiredService<IChatClient>();
        var options = new AIChatOptions { Provider = "aZuRe", ModelId = "assistant" };
        Task<AITtsResponse> next;
        await using (var stream = chat.GetStreamingResponseAsync("Hello", options, deadline.Token).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync());
            var waiting = tts.SynthesizeAsync(new AITtsRequest { Input = "waiting" }, cancel.Token).AsTask();
            Assert.False(waiting.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

            next = tts.SynthesizeAsync(new AITtsRequest { Input = "next" }, deadline.Token).AsTask();
            Assert.False(next.IsCompleted);
            Assert.Single(handler.Requests);
        }

        Assert.Equal("Azure", (await next).Provider);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("speech", handler.Requests[1].Body.GetProperty("model").GetString());
    }

    [Fact]
    public async Task ExplicitConfigurationSectionSupportsAResourceSecretName()
    {
        const string secretName = "AzureTestSecrets:Primary";
        var settings = CreateSettings();
        settings.Remove(Primary + ":ApiKey");
        settings[Primary + ":ApiKeySecretName"] = secretName;

        using var handler = new RecordingHandler();
        using var services = BuildServices(settings, handler, "CustomAI", secretName, "resolved-key");
        var client = services.GetRequiredService<IChatClient>();

        await client.GetResponseAsync("Hello");

        AssertTarget(Assert.Single(handler.Requests), "primary.openai.azure.com", "resolved-key", "assistant-primary");
    }

    [Theory]
    [InlineData(Primary + ":Endpoint", "http://primary.openai.azure.com/", "Endpoint")]
    [InlineData(Primary + ":Endpoint", "https://primary.openai.azure.com/other/path", "Endpoint")]
    [InlineData(Primary + ":ApiKey", null, "ApiKey")]
    [InlineData("Models:Chat:Default:Model", "missing-alias", "missing-alias")]
    public void InvalidConfigurationFailsBeforeNetwork(string setting, string? value, string errorDetail)
    {
        var settings = CreateSettings();
        settings[setting] = value;

        using var handler = new RecordingHandler();
        using var services = BuildServices(settings, handler);

        var error = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<AIOptions>>().Value);

        Assert.Contains(errorDetail, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UnmappedExplicitModelFailsBeforeNetwork()
    {
        using var handler = new RecordingHandler();
        using var services = BuildServices(CreateSettings(), handler);
        var client = services.GetRequiredService<IChatClient>();
        var request = new AIChatOptions
        {
            Provider = "Azure",
            ModelId = "missing-alias"
        };

        var error = await Assert.ThrowsAsync<AIConfigurationException>(async () => await client.GetResponseAsync("Hello", request));

        Assert.Contains("missing-alias", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.Requests);
    }

    private static Dictionary<string, string?> CreateSettings() => new()
    {
        ["Models:Chat:Default:Provider"] = "Azure",
        ["Models:Chat:Default:Model"] = "assistant",
        ["Models:Chat:Default:MaxOutputTokens"] = "64",
        [Primary + ":Endpoint"] = "https://primary.openai.azure.com",
        [Primary + ":ApiKey"] = "primary-key",
        [Secondary + ":Endpoint"] = "https://secondary.openai.azure.com/openai/v1/",
        [Secondary + ":ApiKey"] = "secondary-key",
        [Chat + ":assistant:0:Resource"] = "primary",
        [Chat + ":assistant:0:Deployment"] = "assistant-primary",
        [Chat + ":assistant:1:Resource"] = "secondary",
        [Chat + ":assistant:1:Deployment"] = "assistant-secondary",
        [Chat + ":reasoning:0:Resource"] = "secondary",
        [Chat + ":reasoning:0:Deployment"] = "reasoning-secondary",
    };

    private static ServiceProvider BuildServices(
        Dictionary<string, string?> settings, RecordingHandler handler,
        string section = AIOptions.SectionName, string? secretName = null, string? secretValue = null)
    {
        var values = settings.ToDictionary(pair => $"{section}:{pair.Key}", pair => pair.Value);
        if (secretName is not null)
        {
            values.Add(secretName, secretValue);
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        var builder = section == AIOptions.SectionName
            ? services.AddMicroserviceAI(configuration)
            : services.AddMicroserviceAI(configuration.GetSection(section));
        builder.AddAzure();
        services.AddHttpClient("MS.Microservice.AI.Azure").ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static void AssertTarget(SentRequest sent, string host, string apiKey, string deployment)
    {
        Assert.Equal($"https://{host}/openai/v1/chat/completions", sent.Uri.AbsoluteUri);
        Assert.Equal(apiKey, Assert.Single(sent.ApiKeys));
        Assert.False(sent.HasAuthorization);
        Assert.Equal(deployment, sent.Body.GetProperty("model").GetString());
    }

    private sealed record SentRequest(Uri Uri, string[] ApiKeys, bool HasAuthorization, JsonElement Body);

    private sealed class RecordingHandler(Func<HttpResponseMessage>? response = null) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var payload = JsonDocument.Parse(json);
            Requests.Add(new SentRequest(request.RequestUri!,
                request.Headers.TryGetValues("api-key", out var keys) ? keys.ToArray() : [],
                request.Headers.Contains("Authorization"),
                payload.RootElement.Clone()));
            return response?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"hello"}}]}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
