using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Tests;
using Xunit;

namespace MS.Microservice.AI.Azure.Tests;

public sealed class AzureChatProtocolTests() : ChatProtocolTestsBase("Azure")
{
    protected override void RegisterProvider(IServiceCollection services, Dictionary<string, string?> settings, bool custom)
    {
        settings["AzureCloud:CHAT:Resources:main:Endpoint"] = custom
            ? "https://custom.azure.invalid/openai/v1/"
            : "https://main.azure.invalid";
        settings["AzureCloud:CHAT:Resources:main:Secret"] = "azure-key";
        foreach (var model in new[] { "default-model", "scenario-model", "override", "first", "second" })
        {
            settings[$"AzureCloud:CHAT:Models:{model}:Resource"] = "main";
            settings[$"AzureCloud:CHAT:Models:{model}:Deployment"] = model;
        }
        services.AddMicroserviceAI(new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).AddAzure();
    }

    protected override void AssertTarget(Sent call, bool custom)
    {
        var host = custom ? "custom.azure.invalid" : "main.azure.invalid";
        Assert.Equal($"https://{host}/openai/v1/chat/completions", call.Url);
        Assert.Equal("azure-key", call.ApiKey);
        Assert.Null(call.Authorization);
    }
}
