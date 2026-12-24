using Microsoft.Extensions.AI;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.Samples.EducationalImages;
using MS.Microservice.Samples.EducationalImages.Models;

namespace MS.Microservice.Samples.EducationalImages.Tests;

public sealed class DependencyInjectionTests
{
    [Fact]
    public void AddImagePromptPipeline_ShouldRegisterPlanGeneratorClient_AsSingleton()
    {
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(new FakeChatClient());

        services.AddImagePromptPipeline();

        using var provider = services.BuildServiceProvider();
        var client1 = provider.GetRequiredService<IPlanGeneratorClient>();
        var client2 = provider.GetRequiredService<IPlanGeneratorClient>();

        client1.Should().BeOfType<PlanGeneratorClient>();
        client1.Should().BeSameAs(client2); // Singleton
    }

    [Fact]
    public void AddImagePromptPipeline_ShouldRegisterWordImagePromptPipeline_AsTransient()
    {
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(new FakeChatClient());

        services.AddImagePromptPipeline();

        using var provider = services.BuildServiceProvider();
        var pipeline1 = provider.GetRequiredService<WordImagePromptPipeline>();
        var pipeline2 = provider.GetRequiredService<WordImagePromptPipeline>();

        pipeline1.Should().NotBeNull();
        pipeline1.Should().NotBeSameAs(pipeline2); // Transient
    }

    [Fact]
    public async Task AddImagePromptPipeline_ShouldUseCustomScenario_WhenProvided()
    {
        var fakeChat = new FakeChatClient();
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(fakeChat);

        services.AddImagePromptPipeline("MyPromptScenario");

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IPlanGeneratorClient>();

        var input = new WordImageInput("A", "A", "letter A", WordImageCardType.Alphabet);
        await client.GenerateAlphabetPlanAsync(input);

        fakeChat.LastScenario.Should().Be("MyPromptScenario");
        fakeChat.LastModel.Should().BeNull();
    }

    [Fact]
    public async Task AddImagePromptPipeline_ShouldUseDefaultScenario_WhenNullProvided()
    {
        var fakeChat = new FakeChatClient();
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(fakeChat);

        services.AddImagePromptPipeline(scenario: null!);

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IPlanGeneratorClient>();

        var input = new WordImageInput("A", "A", "letter A", WordImageCardType.Alphabet);
        await client.GenerateAlphabetPlanAsync(input);

        fakeChat.LastScenario.Should().Be(PlanGeneratorClient.DefaultScenario);
    }

    [Fact]
    public void AddImagePromptPipeline_ShouldRegisterSceneGroupingAgent_AsSingleton()
    {
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(new FakeChatClient());

        services.AddImagePromptPipeline();

        using var provider = services.BuildServiceProvider();
        var agent1 = provider.GetRequiredService<ISceneGroupingAgent>();
        var agent2 = provider.GetRequiredService<ISceneGroupingAgent>();

        agent1.Should().BeOfType<SceneGroupingAgent>();
        agent1.Should().BeSameAs(agent2); // Singleton
    }

    [Fact]
    public void AddImagePromptPipeline_ShouldRegisterImageGenerationOrchestrator_AsTransient()
    {
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(new FakeChatClient());
        services.AddSingleton<IAIImageGenerationClient>(new FakeImageGenerationClient());

        services.AddImagePromptPipeline();

        using var provider = services.BuildServiceProvider();
        var orch1 = provider.GetRequiredService<ImageGenerationOrchestrator>();
        var orch2 = provider.GetRequiredService<ImageGenerationOrchestrator>();

        orch1.Should().NotBeNull();
        orch1.Should().NotBeSameAs(orch2); // Transient
    }

    [Fact]
    public void AddImagePromptPipeline_ShouldRegisterSentenceEditDeltaAgent_AsTransient()
    {
        var services = new ServiceCollection();
        RegisterLoggerStub(services);
        services.AddSingleton<IChatClient>(new FakeChatClient());

        services.AddImagePromptPipeline();

        using var provider = services.BuildServiceProvider();
        var agent1 = provider.GetRequiredService<SentenceEditDeltaAgent>();
        var agent2 = provider.GetRequiredService<SentenceEditDeltaAgent>();

        agent1.Should().NotBeNull();
        agent1.Should().NotBeSameAs(agent2); // Transient
    }

    // ── Test doubles ──

    private static void RegisterLoggerStub(IServiceCollection services)
    {
        services.AddSingleton<ILogger<PlanGeneratorClient>>(NullLogger<PlanGeneratorClient>.Instance);
        services.AddSingleton<ILogger<WordImagePromptPipeline>>(NullLogger<WordImagePromptPipeline>.Instance);
        services.AddSingleton<ILogger<SentenceEditDeltaAgent>>(NullLogger<SentenceEditDeltaAgent>.Instance);
        services.AddSingleton<ILogger<ImageGenerationOrchestrator>>(NullLogger<ImageGenerationOrchestrator>.Instance);
        services.AddSingleton<ILogger<SceneGroupingAgent>>(NullLogger<SceneGroupingAgent>.Instance);
    }

    private sealed class FakeChatClient : IChatClient
    {
        public string? LastModel
        {
            get; private set;
        }
        public string? LastScenario
        {
            get; private set;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            LastModel = options?.ModelId;
            LastScenario = (options as AIChatOptions)?.Scenario;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "<Output>{\"mainSubject\":\"test\"}</Output>")));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class FakeImageGenerationClient : IAIImageGenerationClient
    {
        public ValueTask<AIImageResponse> GenerateAsync(
            AIImageGenerationRequest request, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(new AIImageResponse
            {
                Provider = "fake",
                Model = "fake",
                Images = [new AIImageData { Url = "https://fake.url/image.png" }]
            });
        }

        public ValueTask<AIImageResponse> EditAsync(
            AIImageEditRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}