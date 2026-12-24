using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.QuestionGeneration.AIChat;
using MS.Microservice.AI.QuestionGeneration.Contracts;
using MS.Microservice.AI.QuestionGeneration.Serialization;

string[] providers = ["OpenAI", "Azure", "DeepSeek", "Qwen"];
var settings = new Dictionary<string, string?>
{
    ["AI:Models:Chat:Default:Provider"] = "OpenAI",
    ["AI:Models:Chat:Default:Model"] = "sample",
    ["AzureCloud:CHAT:Resources:main:Endpoint"] = "https://main.azure.invalid",
    ["AzureCloud:CHAT:Resources:main:Secret"] = "offline",
    ["AzureCloud:CHAT:Models:sample:Resource"] = "main",
    ["AzureCloud:CHAT:Models:sample:Deployment"] = "sample"
};
foreach (var name in providers)
{
    settings[$"AI:Providers:{name}:MaxRetryAttempts"] = "0";
    if (name != "Azure")
    {
        settings[$"AI:Providers:{name}:ApiKey"] = "offline";
    }
}

var services = new ServiceCollection();
services.AddMicroserviceAI(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
    .AddOpenAI().AddAzure().AddDeepSeek().AddQwen();
services.AddQuestionGeneration();
foreach (var name in providers)
{
    services.AddHttpClient($"MS.Microservice.AI.{name}")
        .ConfigurePrimaryHttpMessageHandler(() => new OfflineHandler(name));
}
using var host = services.BuildServiceProvider();
var client = host.GetRequiredService<IChatClient>();
foreach (var name in providers)
{
    await CheckChat(client, name);
}
if (host.GetRequiredService<IQuestionModelClient>() is not AIChatQuestionModelClient)
{
    throw new InvalidOperationException("Unexpected question client.");
}

var resolver = new LocalResolver();
using var manual = new RoutingAIChatClient(resolver, new DefaultAIProviderFactory([new LocalProvider()], [], [], [], []));
await CheckChat(manual, "Local");
_ = new AIChatQuestionModelClient(manual, resolver, new SystemTextJsonQuestionContract(),
    Options.Create(new QuestionGenerationOptions()), TimeProvider.System, NullLogger<AIChatQuestionModelClient>.Instance);
Console.WriteLine("Question generation: DI and manual construction passed.");

foreach (var name in providers.Concat(["Abstractions", "Core", "QuestionGeneration"]))
{
    CheckPublicApi(Assembly.Load($"MS.Microservice.AI.{name}"));
}

static void CheckPublicApi(Assembly assembly)
{
    string[] removed = ["IAIChatClient", "AIChatRequest", "AIChatMessage", "AIChatResponse",
        "AIChatStreamChunk", "AIChatResponseFormat", "AIChatResponseFormatKind"];
    foreach (var type in assembly.GetExportedTypes())
    {
        var chat = type == typeof(IAIChatProvider) || type == typeof(RoutingAIChatClient);
        if (removed.Contains(type.Name) || (chat && type.GetMember("StreamAsync").Length != 0))
        {
            throw new InvalidOperationException($"Retired contract: {type}");
        }

        // 属性和事件由公开访问器覆盖。参数和返回值还要检查数组元素和嵌套泛型。
        var methods = type.GetMethods();
        var signatures = methods.Cast<MethodBase>().Concat(type.GetConstructors())
            .SelectMany(m => m.GetParameters()).Select(p => p.ParameterType)
            .Concat(methods.Select(m => m.ReturnType))
            .Concat(type.GetFields().Select(f => f.FieldType))
            .Concat(type.GetInterfaces())
            .Append(type.BaseType);
        foreach (var signature in signatures.OfType<Type>())
        {
            if (UsesSdk(signature))
            {
                throw new InvalidOperationException($"SDK type exposed by {type}: {signature}");
            }
        }
    }
    Console.WriteLine($"{assembly.GetName().Name} {assembly.GetName().Version} {assembly.ManifestModule.ModuleVersionId}");
}

static bool UsesSdk(Type type)
{
    if (type.GetElementType() is Type element)
    {
        return UsesSdk(element);
    }
    return type.Assembly.GetName().Name is "OpenAI" or "System.ClientModel" or "Microsoft.Extensions.AI.OpenAI"
        || type.GetGenericArguments().Any(UsesSdk);
}

static async Task CheckChat(IChatClient client, string provider)
{
    ChatMessage[] messages = [new(ChatRole.User, "hello")];
    var options = new AIChatOptions { Provider = provider, ModelId = "sample" };
    var response = await client.GetResponseAsync(messages, options);
    var text = new StringBuilder();
    var parts = 0;
    await foreach (var update in client.GetStreamingResponseAsync(messages, options))
    {
        if (!string.IsNullOrEmpty(update.Text))
        {
            text.Append(update.Text);
            parts++;
        }
    }
    if (response.Text != provider || text.ToString() != provider || parts != 2)
    {
        throw new InvalidOperationException($"Unexpected chat result for {provider}.");
    }
    Console.WriteLine($"{provider}: regular and streaming passed.");
}

// 仅替换 HTTP 发送，供应商注册、请求序列化和流式解码都由包内实现完成。
file sealed class OfflineHandler(string provider) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var stream = json.RootElement.TryGetProperty("stream", out var value) && value.GetBoolean();
        var body = stream
            ? $$$"""
                data: {"id":"s","object":"chat.completion.chunk","created":1,"model":"sample","choices":[{"index":0,"delta":{"role":"assistant","content":"{{{provider[..1]}}}"},"finish_reason":null}]}

                data: {"id":"s","object":"chat.completion.chunk","created":1,"model":"sample","choices":[{"index":0,"delta":{"content":"{{{provider[1..]}}}"},"finish_reason":"stop"}]}

                data: [DONE]


                """
            : $$$"""{"id":"r","object":"chat.completion","created":1,"model":"sample","choices":[{"index":0,"message":{"role":"assistant","content":"{{{provider}}}"},"finish_reason":"stop"}]}""";
        return new HttpResponseMessage
        {
            Content = new StringContent(body, Encoding.UTF8, stream ? "text/event-stream" : "application/json")
        };
    }
}

file sealed class LocalResolver : IAIModelResolver
{
    public AIResolvedModel ResolveChatModel(AIChatOptions request) =>
        new() { Provider = request.Provider!, Model = request.ModelId! };

    public AIResolvedModel ResolveTtsModel(AITtsRequest request) => throw new NotSupportedException();
    public AIResolvedModel ResolveAsrModel(AIAsrRequest request) => throw new NotSupportedException();
    public AIResolvedModel ResolveImageGenerationModel(AIImageGenerationRequest request) => throw new NotSupportedException();
    public AIResolvedModel ResolveImageEditModel(AIImageEditRequest request) => throw new NotSupportedException();
}

file sealed class LocalProvider : IAIChatProvider
{
    public string Name => "Local";

    public ValueTask<ChatResponse> GetResponseAsync(AIResolvedModel model, IReadOnlyList<ChatMessage> messages,
        AIChatOptions options, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, model.Provider)));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(AIResolvedModel model,
        IReadOnlyList<ChatMessage> messages, AIChatOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new ChatResponseUpdate(ChatRole.Assistant, "Lo");
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return new ChatResponseUpdate(ChatRole.Assistant, "cal");
    }
}
