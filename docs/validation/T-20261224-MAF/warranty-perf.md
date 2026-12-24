# 保修工作流对照方法

分别在基线和候选工作树根目录建立 artifacts/maf/perf，将下面两段保存为 perf.csproj 和 Program.cs。使用同一台 Windows x64 主机和 .NET SDK 11.0.101。运行 dotnet publish artifacts/maf/perf -c Release -o artifacts/maf/published，再在相同工作目录运行 dotnet artifacts/maf/published/perf.dll。两个版本各用独立进程、独立空目录。测试期间不并行运行其他测试。

查询使用保修示例的有效凭证和本地存储，单并发，每进程预热 10 轮、测量 60 轮。完整请求包含创建、运行和读取回放。恢复样本在首步结束后重新创建宿主，从已持久化的版本继续执行至完成，测量中位耗时。硬退出和结果核对另由 PostgreSQL 恢复测试验证。进程峰值按 Windows PeakWorkingSet64 统计，包含 JIT 和程序集加载。时间单位为毫秒。

~~~xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup><ProjectReference Include="../../../samples/AI/MS.Microservice.Samples.Warranty/MS.Microservice.Samples.Warranty.csproj" /></ItemGroup>
</Project>

~~~

~~~csharp
using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.Samples.Warranty;
using MS.Microservice.Samples.Warranty.Domain;
using System.Diagnostics;
using System.Text.Json;
var store = new LocalRunStore(Path.Combine("artifacts/maf/data", Guid.NewGuid().ToString("N")));
List<double> times = [];
List<double> resume = [];
for (int n = -10; n < 60; n++)
{
    var demo = new WarrantyDemo(store, WarrantyCase.Valid);
    var watch = Stopwatch.StartNew();
    var run = await demo.RunAsync("run" + n);
    var elapsed = watch.Elapsed.TotalMilliseconds;
    if (run.Snapshot.Answer?.Answer != WarrantyRules.Covered || run.Snapshot.Usage.Requests != 0 || !demo.Calls.SequenceEqual(["purchase", "terms"]))
    {
        throw new InvalidOperationException();
    }
    string id = "resume" + n;
    var s = await demo.Kernel.StartAsync(id, WarrantyRules.Goal, "Valid");
    s = await demo.Kernel.StepAsync(id, s.Version);
    watch.Restart();
    var after = await new WarrantyDemo(store, WarrantyCase.Valid).Kernel.RunAsync(id, s.Version);
    var recovery = watch.Elapsed.TotalMilliseconds;
    if (after.Answer?.Answer != WarrantyRules.Covered)
    {
        throw new InvalidOperationException();
    }
    if (n >= 0)
    {
        times.Add(elapsed);
        resume.Add(recovery);
    }
}
times.Sort();
resume.Sort();
Console.WriteLine(JsonSerializer.Serialize(new { p50 = times[29], p95 = times[56], recovery = resume[29], peak = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0, times, resume }));

~~~
