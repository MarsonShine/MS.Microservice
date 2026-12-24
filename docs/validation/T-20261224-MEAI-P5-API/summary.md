# MEAI 迁移 P5　七包版本与公共 API

2026-12-24。检查从 P4 提交 `5d81245e23481e1645853e8d90f89c3c6fa396ee` 开始。Windows、.NET SDK 11.0.101、PowerShell 7、Release、net11.0。仅在本地生成验证包，日志和原始包保存在 `artifacts/meai-20261224/p5-policy/`。

<a id="historical"></a>

## 固定历史基线与契约审查

先使用同一组 `3a48c1b04d5783fef2d15f227e02f180e9779b97` 的包分别验证 P1（`e9251026f88d5650aee417926d0c5b93b00aa6e9`）与 P4。逐包比较 SDK 诊断编号、类型、成员完整签名及程序集路径，两组 18 条诊断完全一致。P1 的父提交是冻结旧调用方的 P0（`4a3cfdb`）。[18 条完整诊断](historical-diagnostics.json)保留 SDK 消息中的成员签名、程序集和方向，去除机器路径及重复的构建摘要。原始日志见 `p1-evidence/candidate-review/` 和 `historical/candidate-review/`。门禁不读取这份证据。

| 包 | 历史结果 | 逐项核对的变化及处理 |
|---|---|---|
| Abstractions | FAIL，CP0001 × 7 | 移除 `IAIChatClient`、`AIChatRequest`、`AIChatMessage`、`AIChatResponse`、`AIChatStreamChunk`、`AIChatResponseFormat`、`AIChatResponseFormatKind`。宿主改用 MEAI 客户端、标准消息、选项、响应、更新和格式 |
| Abstractions | FAIL，CP0002 × 3，CP0006 × 3 | `IAIChatProvider.GetResponseAsync`、`StreamAsync` 和 `IAIModelResolver.ResolveChatModel` 的旧签名删除。接口增加 `GetResponseAsync`、`GetStreamingResponseAsync` 和 `ResolveChatModel` 的新签名。自定义实现须同步迁移 |
| Core | FAIL，CP0002 × 3 | `DefaultAIModelResolver.ResolveChatModel` 改收 `AIChatOptions`。`RoutingAIChatClient` 原有的 `GetResponseAsync` 和 `StreamAsync` 改为 MEAI 的普通与流式调用 |
| Core | FAIL，CP0008 × 1 | `RoutingAIChatClient` 现在实现 `IChatClient`。原有的 `IAIChatClient` 注册和注入点必须迁移 |
| QuestionGeneration | FAIL，CP0002 × 1 | `AIChatQuestionModelClient` 的构造函数首参改为 `IChatClient`。手动构造和替身需要更新 |
| OpenAI、Azure、DeepSeek、Qwen | PASS，各 0 条 | 四个 Provider 的公开 API 仍受原基线保护，内部依赖要求与 Core 成组部署 |
| Threading | PASS，0 条 | Core 的项目依赖，继续沿用原基线和独立版本 |

[原调用方验证](../T-20261224-MEAI/summary.md)记录了原源码重编译的 `CS0246`、`CS0535` 和旧程序因缺少 `AIChatResponse` 抛出的 `TypeLoadException`。[四家混装验证](../T-20261224-MEAI-SDK/summary.md)保留了只替换 Core 时的类型加载错误。按[决策 0005](../../decisions/0005-ai-chat-package-contracts.md)划分当前契约，以上历史差异继续保留。

## 版本与依赖

[七个项目](../../../MS.Microservice.AI/src/)引用 [AIChatVersionPrefix](../../../Directory.Build.props)。可在仓库根目录使用两个新的输出目录复查。命令只生成本地包。

```powershell
./build/pack-release-modules.ps1 -GitHubPackages -OutputDirectory artifacts/p5-github
./build/pack-release-modules.ps1 -Tag nuget-v1.0.0-rc.1 -Prerelease $true -OutputDirectory artifacts/p5-tag
```

| 检查 | 结果 |
|---|---|
| GitHub Packages 配置 | PASS。20 包中七个 AI 包均为 `1.0.0`。Threading 仍为 `0.1.0`。其余项目沿用原有版本，AgentHarness 未进入清单 |
| NuGet 发布标签 | PASS。20 包及内部依赖均为 `1.0.0-rc.1`。未创建标签 |
| 包内容 | PASS。两套清单共 40 个包。逐包重新计算 SHA-256，核对包名、版本、`lib/net11.0` 下同名 DLL 和依赖顺序。见 `final/github/`、`final/tag/`、`final/pack-audit.log` |
| 版本反例 | PASS。旧主版本 `nuget-v0.9.99`、大写预发布标识、标签与预发布标记不符均在打包前被拒绝。隔离副本只将 Qwen 改为 `1.0.1` 时，GitHub 打包脚本拒绝这组产物。见 `versions-negative-full.log` |

从两套包的 `.nuspec` 核实了以下直接依赖。

- Abstractions 引用 `Microsoft.Extensions.AI.Abstractions 11.0.1`。Core 引用 Abstractions 和 Threading，QuestionGeneration 引用 Abstractions。
- 四个 Provider 都依赖 Abstractions 和 Core。七包中只有四个 Provider 直接引用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`。
- AI 包之间的依赖版本是对应构建的最低版本。还原成功不能保证旧 Provider 与新版 Core 能混装。按[升级顺序](../../../MS.Microservice.AI/README.md#chat-api-migration)核对宿主最终解析的版本。
