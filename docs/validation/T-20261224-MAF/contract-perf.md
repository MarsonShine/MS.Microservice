# 合同审核复测

分别导出 f7d9d2c 和 P6 源码，在各自根目录的 artifacts/maf/p6/perf 保存下面的 perf.csproj 和 Program.cs。使用 dotnet publish artifacts/maf/p6/perf -c Release -o artifacts/maf/p6/base 发布基线，候选输出到 new。单进程顺序用 dotnet 执行两个目录的 perf.dll。每版使用独立空目录和离线模型，预热 3 轮，测量 20 轮。完整耗时含第一次查询后重开宿主的恢复时间，延迟取排序后的第 10 和第 19 项，峰值为进程工作集。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../../../samples/AI/MS.Microservice.Samples.Contracts/MS.Microservice.Samples.Contracts.csproj" />
  </ItemGroup>
</Project>
```

```csharp
using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.Samples.Contracts;
using MS.Microservice.Samples.Contracts.Domain;
using System.Diagnostics;
using System.Text.Json;

var store = new LocalRunStore(Path.Combine("artifacts/maf/p6/data", Guid.NewGuid().ToString("N")));
List<double> times = [];
List<double> recovery = [];
for (int i = -3; i < 20; i++)
{
    string id = "review" + i;
    ContractDemo Open() => new(store, id, ContractLibrary.Second, new ContractModel(revise: true));
    var demo = Open();
    var timer = Stopwatch.StartNew();
    var start = await demo.StartAsync();
    var proposal = await demo.Kernel.StepAsync(id, start.Version);
    var saved = await demo.Kernel.StepAsync(id, proposal.Version);
    var first = timer.Elapsed.TotalMilliseconds;
    timer.Restart();
    var next = Open();
    var result = await next.Kernel.RunAsync(id, saved.Version);
    var after = timer.Elapsed.TotalMilliseconds;
    if (result.Usage.SentRequests != 5 || result.Usage.ToolCalls != 3 || !demo.Calls.SequenceEqual(["main"]) ||
        !next.Calls.SequenceEqual(["addendum", "confirmation"]) ||
        JsonSerializer.Deserialize<PaymentSuggestion>(result.Answer!.Answer) != new PaymentSuggestion("v2", 30))
    {
        throw new InvalidOperationException();
    }

    if (i >= 0)
    {
        times.Add(first + after);
        recovery.Add(after);
    }
}

times.Sort();
recovery.Sort();
Console.WriteLine(JsonSerializer.Serialize(new
{
    p50 = times[9],
    p95 = times[18],
    resume = recovery[9],
    peak = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0,
    times,
    recovery
}));
```
