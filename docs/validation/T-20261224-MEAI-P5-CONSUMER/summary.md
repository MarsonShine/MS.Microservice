# P5 第 3 项　七个 AI 包的独立消费验证

2026-12-24 在 Windows、PowerShell 7、.NET SDK 11.0.101、net11.0 Release 下通过。检查起点为 `c480a2c`，直接使用[前一步生成的包](../T-20261224-MEAI-P5-API/summary.md)。未改生产代码、调用真实云服务或发布包。

## 如何复验

从仓库根目录把已有本地发布包目录传给[验证脚本](../../../build/validate-ai-consumption.ps1)。目录应包含打包脚本生成的 `packages.sha256.json`、七个 AI 包和 Core 依赖的 Threading。需要重新打包时，参照[本地打包命令](../T-20261224-MEAI-P5-API/summary.md#版本与依赖)。

```powershell
./build/validate-ai-consumption.ps1 -PackageDirectory artifacts/p5-github
./build/validate-ai-consumption.ps1 -PackageDirectory artifacts/p5-tag
```

每次运行在临时目录生成控制台项目和独立的 NuGet 缓存。项目只直接引用七个 AI 包，锁定清单版本。所有 `MS.Microservice.*` 包只能从本地目录还原，外部依赖使用 nuget.org。脚本检查清单哈希、依赖图和输出 DLL，然后运行[消费程序](../../../build/consumers/AIConsumer.cs)。控制台会打印临时目录、实际加载的程序集版本与 MVID。

本次输入目录是 `artifacts/meai-20261224/p5-policy/final/` 下的 `github` 和 `tag`。下文日志相对 `artifacts/meai-20261224/p5-consumer/`。

## 结果

| 项目 | 实测 |
|---|---|
| 包来源和版本 | PASS。七包分别为 `1.0.0` 和 `1.0.0-rc.1`，Threading 分别为 `0.1.0` 和 `1.0.0-rc.1`。逐包核对 NuGet 来源、缓存包 SHA-256、包内与宿主 DLL。两组 AI 程序集版本均为 `1.0.0.0`，对应 MVID 不同。见 `verified-dlls.json` |
| 依赖和公开 API | PASS。逐包追踪还原图。只有 OpenAI、Azure、DeepSeek、Qwen 引入 OpenAI 和 Microsoft.Extensions.AI.OpenAI。反射检查导出类型的基类、接口、公开字段、构造参数、方法参数和返回类型，含嵌套泛型，未发现 SDK 类型泄漏。七个已移除类型和旧流式入口均未恢复 |
| 迁移后的调用方 | PASS。两次独立编译均零警告、零错误。DI 解析 `IChatClient`，四家 Chat Completions 都通过普通请求和两段流式文本检查。仅替换 HTTP 处理器。自定义 `IAIModelResolver` 和 `IAIChatProvider` 经手动构造的路由客户端完成同样调用。出题客户端通过 DI 和手动构造。见 `final.log`、`prerelease.log` |
| 错误输入 | PASS。清单缺少 Qwen 和 Abstractions 校验和错误时，分别在还原前拒绝。在临时还原图中给 MEAI 抽象包增加 OpenAI 依赖，脚本识别了 Abstractions 的间接引用。临时测试类型公开 `List<OpenAI.Chat.ChatClient>` 时，签名检查也按预期失败。见 `negative.log`、`probes.log` 和 `leak.log` |
| P0 原调用方 | **旧契约 FAIL，符合预期**。取自 `4a3cfdb` 的源码改为引用本地七包后，编译报 `CS0246`、`CS0535`。原二进制加载新版依赖时因缺少 `AIChatResponse` 抛出 `TypeLoadException`。见 `old-build.log`、`old-run.log`、`legacy-host.log` |

旧调用方单独验证。其 DLL 与 [P0 留存哈希](../T-20261224-MEAI/summary.md)一致。仅为满足该程序的额外引用保留 P0 的三个 AgentHarness 程序集。通过宿主追踪及文件哈希核对了七包路径和内容。新宿主没有引用旧程序集。

## 使用包内程序集运行测试

在独立目录重建 AI 解决方案，零警告、零错误。复制六个相关测试项目的 Release 输出，在副本中将对应的 AI 和 Threading DLL 换成核对过的 `1.0.0` 批次文件，逐个运行 `dotnet vstest`。对照每份 TRX 和测试目录 DLL 哈希，合计 **714/714，零跳过**。见 `build.log` 和 `package-tests/*.trx`。

| Core | OpenAI | Azure | DeepSeek | Qwen | QuestionGeneration |
|---|---|---|---|---|---|
| 117 | 135 | 214 | 102 | 107 | 39 |

本次验证使用 NuGet 包，未经过源码导出。[通用导出脚本](../../../build/export-modules.ps1)当前选取的目录不包含四个 Provider 链接的六个共享源码文件。源码导出、全仓回归和整组回退均未在本次验证中执行。见[后续计划](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#p5)。
