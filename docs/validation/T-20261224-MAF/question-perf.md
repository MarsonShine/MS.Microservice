# 出题工作流对照方法

在同一台 Windows x64 主机上用 SDK 11.0.101，先测 c49279d，再测 P2。将以下内容分别保存到每个工作树的 artifacts/maf/p2/perf/perf.csproj 和 Program.cs。运行 dotnet publish artifacts/maf/p2/perf -c Release -o artifacts/maf/p2/out，再运行 dotnet artifacts/maf/p2/out/perf.dll。

进程内使用仓库的短答题定义和 OpenAI 客户端，在 HTTP 处理器读取请求后等待 25 ms，再依次返回空题干、修复后的合法候选和通过的审查。未模拟真实模型推理，未对外发送请求。单并发，预热 10 题，测量 60 题。每题必须产生三次调用、九个 token 和合格候选。发送数含预热，时间单位为毫秒，峰值工作集单位为 MiB。该出题接口无跨进程恢复入口。

~~~xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../../../MS.Microservice.AI/src/MS.Microservice.AI.QuestionGeneration/MS.Microservice.AI.QuestionGeneration.csproj" />
    <ProjectReference Include="../../../../MS.Microservice.AI/src/MS.Microservice.AI.OpenAI/MS.Microservice.AI.OpenAI.csproj" />
    <Compile Include="../../../../MS.Microservice.AI/test/MS.Microservice.AI.QuestionGeneration.Tests/TestFixtures.cs" />
    <PackageReference Include="Microsoft.Extensions.DependencyInjection" />
  </ItemGroup>
</Project>

~~~

~~~csharp
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.OpenAI;
using MS.Microservice.AI.QuestionGeneration.Contracts;
using MS.Microservice.AI.QuestionGeneration.Pipeline;
using MS.Microservice.AI.QuestionGeneration.Serialization;

namespace MS.Microservice.AI.QuestionGeneration.Tests;

internal static class Program
{
    public static async Task Main()
    {
        var contract = new SystemTextJsonQuestionContract();
        using var transport = new Transport();
        using var services = CreateServices(transport);
        var samples = new List<double>();
        for (var n = -10; n < 60; n++)
        {
            transport.Replies.Enqueue(contract.Serialize(TestData.Candidate(stem: "")));
            transport.Replies.Enqueue(contract.Serialize(TestData.Candidate()));
            transport.Replies.Enqueue(contract.Serialize(TestData.AcceptEvaluation()));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = await GenerateAsync(services);
            var elapsed = timer.Elapsed.TotalMilliseconds;
            if (!result.Accepted || result.ModelCalls != 3 || result.TotalTokens != 9 || transport.Replies.Count != 0)
            {
                throw new InvalidOperationException();
            }

            if (n >= 0)
            {
                samples.Add(elapsed);
            }
        }

        samples.Sort();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            p50 = samples[29],
            p95 = samples[56],
            peak = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0,
            transport.Sends,
            samples
        }));
    }

    private static Task<QuestionGenerationResult> GenerateAsync(ServiceProvider services) =>
        services.GetRequiredService<IQuestionGenerationHarness>().GenerateAsync(
            TestData.Context(), TestData.Blueprint(), new QuestionGenerationBudget(maxFormatRetriesPerStage: 0));

    private static ServiceProvider CreateServices(HttpMessageHandler transport)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Providers:OpenAI:ApiKey"] = "offline-test",
            ["AI:Providers:OpenAI:BaseAddress"] = "https://offline.invalid/v1/",
            ["AI:Providers:OpenAI:MaxRetryAttempts"] = "2",
            ["AI:Models:Chat:QuestionGenerationDraft:Provider"] = "OpenAI",
            ["AI:Models:Chat:QuestionGenerationDraft:Model"] = "draft",
            ["AI:Models:Chat:QuestionGenerationDraft:MaxRetryAttempts"] = "0",
            ["AI:Models:Chat:QuestionGenerationRepair:Provider"] = "OpenAI",
            ["AI:Models:Chat:QuestionGenerationRepair:Model"] = "repair",
            ["AI:Models:Chat:QuestionGenerationReview:Provider"] = "OpenAI",
            ["AI:Models:Chat:QuestionGenerationReview:Model"] = "review"
        }).Build();
        var services = new ServiceCollection();
        services.AddMicroserviceAI(configuration).AddOpenAI();
        services.AddHttpClient(OpenAIProviderDefaults.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => transport);
        services.AddQuestionGeneration().AddDefinition<ShortAnswerDefinition>();
        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage Completion(string content, string finish = "stop", string? refusal = null) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                choices = new[] { new { message = new { role = "assistant", content, refusal }, finish_reason = finish } },
                usage = new
                {
                    prompt_tokens = 2,
                    completion_tokens = 1,
                    total_tokens = 3
                }
            })
        };

    private sealed class Transport : HttpMessageHandler
    {
        public Queue<string> Replies { get; } = [];
        public int Sends
        {
            get; private set;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await request.Content!.ReadAsByteArrayAsync(token);
            Sends++;
            await Task.Delay(25, token);
            return Completion(Replies.Dequeue());
        }
    }
}

~~~
