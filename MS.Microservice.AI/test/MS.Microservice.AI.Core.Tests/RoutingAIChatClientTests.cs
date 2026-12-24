using Microsoft.Extensions.AI;
using FluentAssertions;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.Core.Tests;

public sealed class RoutingAIChatClientTests
{
    [Fact]
    public async Task GetResponseAsync_ShouldDelegateToResolvedProvider()
    {
        var provider = new FakeChatProvider("OpenAI");
        var client = new RoutingAIChatClient(
            new FakeModelResolver(new AIResolvedModel
            {
                Provider = "OpenAI",
                Model = "gpt-4.1-mini",
                Timeout = TimeSpan.FromSeconds(100),
            }),
            new FakeProviderFactory(provider));

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]);

        response.AdditionalProperties![AIChatMetadata.Provider].Should().Be("OpenAI");
        response.Text.Should().Be("provider-response");
        provider.GetResponseCallCount.Should().Be(1);
    }

    [Fact]
    public async Task StreamAsync_ShouldDelegateToResolvedProvider()
    {
        var provider = new FakeChatProvider("DeepSeek");
        var client = new RoutingAIChatClient(
            new FakeModelResolver(new AIResolvedModel
            {
                Provider = "DeepSeek",
                Model = "deepseek-v4-pro",
                Timeout = TimeSpan.FromSeconds(80),
            }),
            new FakeProviderFactory(provider));

        var chunks = new List<ChatResponseUpdate>();
        await foreach (var chunk in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hello")]))
        {
            chunks.Add(chunk);
        }

        chunks.Should().HaveCount(2);
        chunks.Last().FinishReason.HasValue.Should().BeTrue();
        provider.StreamCallCount.Should().Be(1);
    }

    [Fact]
    public void GetResponseAsync_ShouldThrow_WhenMessagesAreMissing()
    {
        var client = new RoutingAIChatClient(
            new FakeModelResolver(new AIResolvedModel
            {
                Provider = "OpenAI",
                Model = "gpt-4.1-mini",
                Timeout = TimeSpan.FromSeconds(10),
            }),
            new FakeProviderFactory(new FakeChatProvider("OpenAI")));

        Func<Task> action = async () => await client.GetResponseAsync(Array.Empty<ChatMessage>());

        action.Should().ThrowAsync<AIConfigurationException>()
            .WithMessage("*at least one message*");
    }

    private sealed class FakeModelResolver : IAIModelResolver
    {
        private readonly AIResolvedModel _resolvedModel;

        public FakeModelResolver(AIResolvedModel resolvedModel)
        {
            _resolvedModel = resolvedModel;
        }

        public AIResolvedModel ResolveChatModel(AIChatOptions request) => _resolvedModel;

        public AIResolvedModel ResolveTtsModel(AITtsRequest request) => _resolvedModel;

        public AIResolvedModel ResolveAsrModel(AIAsrRequest request) => _resolvedModel;

        public AIResolvedModel ResolveImageGenerationModel(AIImageGenerationRequest request) => _resolvedModel;

        public AIResolvedModel ResolveImageEditModel(AIImageEditRequest request) => _resolvedModel;
    }

    private sealed class FakeProviderFactory : IAIProviderFactory
    {
        private readonly IAIChatProvider _provider;

        public FakeProviderFactory(IAIChatProvider provider)
        {
            _provider = provider;
        }

        public IAIChatProvider GetRequiredChatProvider(string providerName) => _provider;

        public IAITtsProvider GetRequiredTtsProvider(string providerName) => throw new NotSupportedException();

        public IAIAsrProvider GetRequiredAsrProvider(string providerName) => throw new NotSupportedException();

        public IAIImageGenerationProvider GetRequiredImageGenerationProvider(string providerName) => throw new NotSupportedException();

        public IAIImageEditProvider GetRequiredImageEditProvider(string providerName) => throw new NotSupportedException();
    }

    private sealed class FakeChatProvider : IAIChatProvider
    {
        public FakeChatProvider(string name)
        {
            Name = name;
        }

        public string Name
        {
            get;
        }

        public int GetResponseCallCount
        {
            get; private set;
        }

        public int StreamCallCount
        {
            get; private set;
        }

        public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages, AIChatOptions request, CancellationToken cancellationToken = default)
        {
            GetResponseCallCount++;
            return ValueTask.FromResult(ChatResult.Response(Name, model.Model, null, null, "provider-response", null, null));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages, AIChatOptions request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StreamCallCount++;
            yield return ChatResult.Update(Name, model.Model, null, null, text: "hello");

            await Task.Yield();

            yield return ChatResult.Update(Name, model.Model, null, null, finish: "stop");
        }
    }
}