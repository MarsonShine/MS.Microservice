using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.AI.OpenAI;

namespace MS.Microservice.Samples.AgentHarness.Hosting;

/// <summary>示例默认使用本地脚本。只有明确传入 --live 才读取本机模型配置并创建联网客户端。</summary>
public sealed class DemoModel : IDisposable
{
    private readonly ServiceProvider? services;
    public IModelGateway? Gateway
    {
        get;
    }

    public DemoModel(bool live, string scenario, string instructions)
    {
        if (!live)
        {
            return;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Providers:OpenAI:ApiKey"] = Setting("OPENAI_API_KEY")
        }).Build();
        var route = new AIResolvedModel
        {
            Provider = "OpenAI",
            Model = Setting("AGENT_HARNESS_OPENAI_MODEL"),
            Scenario = scenario,
            MaxOutputTokens = 384,
            MaxRetryAttempts = 0
        };
        var registrations = new ServiceCollection();
        registrations.AddMicroserviceAI(configuration).AddOpenAI();
        registrations.AddHttpClient(OpenAIProviderDefaults.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services = registrations.BuildServiceProvider();
        var provider = services.GetRequiredService<IAIProviderFactory>().GetRequiredChatProvider(route.Provider);
        Gateway = new ChatModelGateway(provider, route, instructions);
    }

    private static string Setting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidOperationException($"请先设置 {name}。");
    }

    public void Dispose() => services?.Dispose();
}
