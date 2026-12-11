# Lab 依赖、Npgsql 追踪与 Core Rx 拆包验收

2026-12-11，工作树基线 `4812ae3`，Windows x64，.NET SDK 11.0.101。

| 检查 | 结果 |
| --- | --- |
| Lab 依赖 | 默认安全审计还原成功。Lab 的 `project.assets.json` 和 Release 的 `MS.Microservice.Lab.deps.json` 均包含 `Microsoft.Bcl.Cryptography/10.0.16`，均无 `Microsoft.ApplicationInsights.AspNetCore`。补丁处理 JWT 等依赖链解析到 10.0.2 的 [NU1903 告警](https://github.com/advisories/GHSA-jhxf-6qff-p2jg)。 |
| Npgsql 活动源 | 补充 `Npgsql` 测试参数后，原来的三个来源通过，新增用例失败。注册驱动来源后 Observability 16 项全部通过，默认导出器仍关闭。本机没有运行 PostgreSQL 或 Docker 引擎，未验证真实 SQL span。 |
| Core 与宿主 | Core 1,137 项、ASP.NET Core 120 项全部通过。Lab 的宿主与缓存指标定向测试 7 项通过。 |
| 完整 Lab 套件 | 补齐后台 CSV 的四个操作说明后，Swagger 三项测试均通过。一次运行在 ZIP 解压目录重命名时遇到 Windows 拒绝访问；同一 Release 构建在全新临时目录重跑，445 项通过，15 项跳过，0 项失败。 |
| 独立 NuGet 消费 | 导出四个项目并打包。只引用 Core 的消费者还原图中无 `System.Reactive`。只引用 Core.Reactive 的消费者沿用原命名空间，实际调用 `Partition` 得到预期的两个序列。 |
| 打包 | 按 GitHub Packages 配置在本地打出了 Core 与 Core.Reactive 0.2.0，并检查两份 nuspec。Core.Reactive 引用 Core 0.2.0 和 System.Reactive 6.1.0。按 NuGet 标签 `nuget-v0.2.0-rc.1` 本地预演生成 19 个包，发布清单中 Core 排在 Core.Reactive 前。 |

Core 0.1.0 的本地归档包与 0.2.0 候选包均以 `net11.0` 为目标。SDK ApiCompat 报告的唯一差异是移出 `IObservableExtensions`（CP0001）。显式允许这一个类型后检查通过；在独立对照中额外移去 `TextDiff` 仍会失败。扩展源码为原文件的逐字节迁移。调用这些方法的项目须添加新包并重新编译。[迁移说明](../../../src/MS.Microservice.Core/README.md#rx-扩展迁移)

仓库固定基线提交 `883b907c` 要求 SDK 10.0.401，本机未安装，原版检查命令未通过。使用本机 10.0.116 从同一提交构建诊断包后，分别与拆包前后的 Core 比较，均报告 `PKV006`（原有的 `net10.0 → net11.0` 目标框架变化）。仓库兼容性基线与检查策略保留原配置。

核心验收命令如下。Windows 测试进程的 `TEMP` 与 `TMP` 指向工作树 `artifacts` 下的可写临时目录。

```powershell
dotnet test test/MS.Microservice.Observability.Tests/MS.Microservice.Observability.Tests.csproj -c Release
dotnet test test/MS.Microservice.Core.Tests/MS.Microservice.Core.Tests.csproj -c Release
dotnet test MS.Microservice.AspNetCore/test/MS.Microservice.AspNetCore.Tests/MS.Microservice.AspNetCore.Tests.csproj -c Release
dotnet test test/MS.Microservice.Lab.Tests/MS.Microservice.Lab.Tests.csproj -c Release
./build/validate-module-consumption.ps1 -Modules MS.Microservice.Core.Reactive -ReportPath artifacts/validation/reactive-consumption.json
```
