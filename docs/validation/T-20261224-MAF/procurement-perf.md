# 采购故障恢复性能复测

在 ac26576 和本阶段提交中使用相同的 SDK、项目路径与输入。在仓库根目录下创建 artifacts/maf/p3/perf，将以下两段分别保存为 perf.csproj 和 Program.cs。分别执行 `dotnet publish artifacts/maf/p3/perf -c Release -o artifacts/maf/p3/base` 和输出到 new 目录的命令。关闭并发构建，顺序用 dotnet 运行两个目录中的 perf.dll。

每次使用新的本地目录、同一报价与模拟供应商，单并发，预热 3 次，正式执行 20 次。每轮审批后故意丢失订单回执，再打开宿主核对。端到端计时含恢复，恢复单独统计中位数。延迟以毫秒计，排序后取第 10 和 19 个值。峰值为各进程工作集，包含预热。模型使用脚本，无远程发送。数据不代表公网或生产数据库性能。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../../../samples/AI/MS.Microservice.Samples.Procurement/MS.Microservice.Samples.Procurement.csproj" />
    <Compile Include="../../../../test/MS.Microservice.Samples.AgentHarness.Tests/DemoWorkspace.cs" />
  </ItemGroup>
</Project>
```

```csharp
using System.Diagnostics;
using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.AgentHarness.Tests;
using MS.Microservice.Samples.Procurement;
using static MS.Microservice.Samples.Procurement.ProcurementDemo;

List<double> times = [];
List<double> recovery = [];
for (int i = -3; i < 20; i++)
{
    using var env = new DemoWorkspace();
    var timer = Stopwatch.StartNew();
    var waiting = await env.Open().StartAsync();
    var preview = await env.Open().Kernel.GetApprovalAsync(RequestId, Manager);
    var approved = await env.Open().DecideAsync(preview.ApprovalId, ApprovalChoice.Approve);
    var lost = await env.Open(Fault.LoseOrderReceipt).ContinueAsync();
    var before = timer.Elapsed.TotalMilliseconds;
    timer.Restart();
    var result = await env.Open().ReconcileAsync();
    var after = timer.Elapsed.TotalMilliseconds;
    var effects = env.Supplier().Inspect();
    if (waiting.Status != RunStatus.WaitingApproval || approved.Status != RunStatus.Running ||
        lost.Status != RunStatus.NeedsReconciliation || result.Status != RunStatus.Succeeded ||
        result.Usage.Requests != 0 || effects.OrderCount != 1 || effects.SubmitCalls != 1 ||
        effects.OrderedTotal != 480m)
    {
        throw new InvalidOperationException();
    }

    if (i >= 0)
    {
        times.Add(before + after);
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
