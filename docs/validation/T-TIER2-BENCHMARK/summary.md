# 两组 BenchmarkDotNet 独立进程验收

2026-12-11，基线 `5139289` 加本次试点改动。Windows 10 x64，Intel Core i5-9400（6 核），.NET SDK 11.0.101，运行时 11.0.1。两个 Release 构建均通过，各为 0 警告、0 错误。

正式版 0.15.8 能编译两个项目。EventBus 实跑在 SDK 校验时抛出 `GetRuntimeVersion not implemented for NotRecognized`，进程退出码为 1，未产生测量。两个试点随后使用维护者同意的 0.16.0-preview.2。该依赖仅由两个基准项目引用。[NuGet 版本表](https://www.nuget.org/packages/BenchmarkDotNet#versions-body-tab) · [正式版的 SDK 校验](https://github.com/dotnet/BenchmarkDotNet/blob/v0.15.8/src/BenchmarkDotNet/Validators/DotNetSdkValidator.cs)

两个项目依次运行 ShortRun。每个场景启动一次子进程，预热三轮、测量三轮，并通过准备阶段的业务断言。日志中 23 个测量进程均为 .NET 11.0.1，退出码均为 0。逐行核对 CSV 后，EventBus 的 15 行及 Threading 的 8 行均有数值均值和 `Allocated`。并发场景中的 0 B 是按操作分摊后的报告精度。CI 仅编译这两个项目。

## EventBus

| 场景 | 平均耗时/操作 | 托管分配/操作 |
| --- | ---: | ---: |
| `NewManager` | 11.839 ns | 64 B |
| `NewManagerAndFirstSubscription` | 153.707 ns | 480 B |
| `NewManagerAndTwoSubscriptions` | 264.570 ns | 808 B |
| `GenericKey` | 2.038 ns | 0 B |
| `AddRemoveOne` | 128.651 ns | 96 B |
| `ChurnSecondHandler` | 125.192 ns | 48 B |
| `AddRemoveTwo` | 267.436 ns | 184 B |
| `AddRemoveEight` | 1,067.318 ns | 472 B |
| `RegisterEightNamesAndClear` | 712.219 ns | 1088 B |
| `LookupHit` | 10.813 ns | 0 B |
| `LookupMiss` | 6.321 ns | 0 B |
| `FourReaders` | 3.553 ns | 0 B |
| `ThreeReadersAndWriter` | 11.430 ns | 2 B |
| `FourReadersEightNames` | 5.966 ns | 0 B |
| `FourWriters` | 84.081 ns | 24 B |

单线程写入组以 4,096 轮完整动作作分母，单线程读取以 65,536 次为分母。不同并发组合的分母见[订阅索引测量说明](../../../src/MS.Microservice.EventBus/docs/subscription-performance.md)。在同一台机器上切换代码版本并重复相同配置，才适合比较订阅性能。

## Threading

| 场景 | 平均耗时/操作 | 托管分配/操作 |
| --- | ---: | ---: |
| `CollectReady`，0 项 | 35.02 ns | 120 B |
| `CollectReady`，1 项 | 1,065.69 ns | 560 B |
| `CollectReady`，512 项 | 90,569.12 ns | 21001 B |
| `ReadyOwner` | 200.5 ns | 224 B |
| `ShareFollowers` | 5,713.6 ns | 1144 B |
| `ShareCancellableFollowers` | 51,128.6 ns | 12040 B |
| `CancelOneFollower` | 5,317.4 ns | 1608 B |
| `CollectYielding` | 68.64 μs | 18.89 KB |

批处理结果按整批计，同键等待者按整组计。各组是否包含取消、准备工作和回收结果，见[批处理与同键测量说明](../../../src/MS.Microservice.Threading/docs/performance-review.md)。历史报告使用另一套采样方式，保留原来的七轮中位数。

## 复现

```powershell
dotnet build benchmarks/MS.Microservice.EventBus.Benchmarks -c Release
dotnet build benchmarks/MS.Microservice.Threading.Benchmarks -c Release
dotnet run -c Release --no-build --project benchmarks/MS.Microservice.EventBus.Benchmarks -- --filter '*' --job short
dotnet run -c Release --no-build --project benchmarks/MS.Microservice.Threading.Benchmarks -- --filter '*' --job short
```

本机验收另外用 `--artifacts` 将原始 CSV、HTML 和日志分别定向到 `artifacts/tier2/benchmark-runs/EventBus` 和 `artifacts/tier2/benchmark-runs/Threading`。仓库根目录下仍有 15 个常规基准和 3 个编译器探针，模块目录另有 7 个基准。Documents、Notifications、Search 和 Swagger 这 4 个项目继续共用 `MeasuredOperation.cs`。
