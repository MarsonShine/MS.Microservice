using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.AgentHarness;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.AI.Core;
using MS.Microservice.AI.OpenAI;

var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["AI:Providers:OpenAI:ApiKey"] = "offline",
    ["AI:Providers:Local:ApiKey"] = "offline",
    ["AI:Models:Chat:Default:Provider"] = "Local",
    ["AI:Models:Chat:Default:Model"] = "sample"
}).Build();
var services = new ServiceCollection();
services.AddMicroserviceAI(configuration).AddOpenAI();
services.AddSingleton<IAIChatProvider, LocalProvider>();
using var provider = services.BuildServiceProvider();
var manual = new RoutingAIChatClient(provider.GetRequiredService<IAIModelResolver>(),
    provider.GetRequiredService<IAIProviderFactory>());
var request = new AIChatRequest { Messages = [new AIChatMessage("user", "test")] };
foreach (var client in new[] { manual, provider.GetRequiredService<IAIChatClient>() })
{
    var result = await client.GetResponseAsync(request);
    if (result is not { Text: "test", Model: "sample", Provider: "Local" })
    {
        throw new InvalidOperationException("自定义 Provider 返回结果不符。");
    }
}

var script = new Script();
var definition = new AgentDefinition("demo", "1", new AgentLimits(8, 3, 2, 2, TimeSpan.FromMinutes(1)),
    script, script, [], script);
var actor = new AgentIdentity("local", "reader", "assistant");
var start = await new AgentKernel(definition, actor, new LocalRunStore(args[0])).StartAsync("id", "demo", "1");
var step = await new AgentKernel(definition, actor, new LocalRunStore(args[0])).StepAsync("id", start.Version);
if (step.Version <= start.Version || step.Reason != AgentStopReason.HelpRequested)
{
    throw new InvalidOperationException("重新打开运行后，单步执行结果不符。");
}

foreach (var name in new[] { "Abstractions", "Core", "OpenAI", "Azure", "Qwen", "DeepSeek", "QuestionGeneration", "AgentHarness", "AgentHarness.Adapters" })
{
    var assembly = Assembly.Load($"MS.Microservice.AI.{name}");
    Console.WriteLine($"{assembly.GetName().Name} {assembly.GetName().Version} {assembly.ManifestModule.ModuleVersionId}");
}

file sealed class LocalProvider : IAIChatProvider
{
    public string Name => "Local";

    public ValueTask<AIChatResponse> GetResponseAsync(AIResolvedModel model, AIChatRequest request,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new AIChatResponse { Provider = Name, Model = model.Model, Text = request.Messages[0].Content });

    public IAsyncEnumerable<AIChatStreamChunk> StreamAsync(AIResolvedModel model, AIChatRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

file sealed class Script : IAgentAuthorization, IGoalVerifier, IDecisionSource
{
    public bool CanRun(AgentIdentity actor, string domain) => domain == "demo";
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => false;
    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) => throw new NotSupportedException();

    public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult<AgentProposal>(new RequestHelp("缺少资料"));
}
