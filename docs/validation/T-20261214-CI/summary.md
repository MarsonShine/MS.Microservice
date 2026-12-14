# 2026-12-14 构建规则、覆盖率与 GitHub 自动检查

本地 Release 构建和带覆盖率的全解测试通过。GitHub 已为远端 `master` 开启 C# CodeQL 默认设置。本地验收时 CI 和 Dependabot 配置尚未推送，远端报告上传和首批更新 PR 待验证。

## C# 构建规则

[.editorconfig](../../../.editorconfig) 规定 4 空格缩进、Allman 换行和控制流大括号。[Directory.Build.targets](../../../Directory.Build.targets) 启用编译期检查，只有新增的 IDE0011 和 IDE0055 两类排版诊断按警告处理。首次全解构建分别报告 2,137 和 11,743 条。CI 的 Build 步骤把这两项计数写入摘要，完整警告保存在 `build-warnings` 工件中。单独打包等步骤将这两类警告降为消息，避免重复输出。

[禁用 API 清单](../../../build/BannedSymbols.txt) 按符号匹配 `Task.Wait()` 和 `Task<T>.Result`，依据是[仓库异步调用约定](../../../.github/instructions/00-general.instructions.md)。编译器包仅用于开发，不随模块传递。

| 检查 | 实测结果 |
| --- | --- |
| `dotnet restore --configfile nuget.config`、`dotnet build --no-restore -c Release` | PASS。主解决方案 123 个项目均解析到分析器，构建 0 错误。首次下载超时后，从 NuGet 官方源取得同版本包，`dotnet nuget verify --all` 通过，填充本地缓存后按原配置还原。 |
| 临时项目正反例 | PASS。缺大括号和单行块触发 IDE0011、IDE0055。两处同步等待分别触发 RS0030。改用 await 和多行块后 0 警告、0 错误。用工作流中的 Bash 管道复测，RS0030 仍使步骤返回失败。 |
| CI Build 脚本本地复跑 | PASS。增量构建 0 错误，步骤摘要为 IDE0011 共 1,960 条、IDE0055 共 10,580 条，与这次编译输出的 12,540 条警告一致。已跳过编译的项目不重复计数。 |
| `./build/validate-build-layout.ps1`、两个试点的 Release 构建、`dotnet pack src/MS.Microservice.Threading -c Release --no-build` | PASS。Docker 还原图含 18 个项目。EventBus 和 Threading 基准均构建成功。Threading 样包中没有禁用 API 分析器、规则文件或 Coverlet 依赖。 |

## 测试覆盖率

[dotnet-ci.yml](../../../.github/workflows/dotnet-ci.yml) 的常规全解测试使用 [coverlet.runsettings](../../../coverlet.runsettings)。原有 16 个项目保留显式引用，其他测试项目通过共享构建配置补齐采集器。另行开启的 Messaging 故障恢复集成步骤独立运行。

```sh
dotnet tool restore
dotnet test --no-build -c Release --verbosity normal --collect "XPlat Code Coverage" --settings coverlet.runsettings --results-directory artifacts/test-results
dotnet tool run reportgenerator -- "-reports:artifacts/test-results/*/coverage.cobertura.xml" "-filefilters:-*.g.cs" "-targetdir:artifacts/coverage" "-reporttypes:Html;MarkdownSummaryGithub;Cobertura"
```

**PASS**。52 个测试程序集，3,928 项通过、0 项失败、160 项跳过。ReportGenerator 5.5.10 合并了 52 份独立的 Cobertura 输入，覆盖 61 个程序集。按一级结果目录匹配，避免重复读取 TRX 附件副本。生成报告时过滤采集器仍保留的两份 `LoggerMessage.g.cs`，与现有生成代码排除规则一致。

| 度量 | 已覆盖 | 可覆盖 | 比例 |
| --- | ---: | ---: | ---: |
| 行 | 12,094 | 14,258 | 84.8% |
| 分支 | 6,869 | 8,572 | 80.1% |

已核对 HTML、合并的 Cobertura XML 和写入步骤摘要的 Markdown。未设置覆盖率阈值。测试失败时也会尝试汇总已生成的数据，测试失败状态保持不变。

本机为 Windows、SDK 11.0.101。全解测试额外使用 `--logger trx` 和独立的结果目录。沿用[此前的本机设置](../T-20261214-AUDIT/summary.md#全解复验)，仅 Rendering 与 Notifications 的输出位于 C 盘，并用系统 dotnet 加载测试宿主。E 盘清单触发 Windows 来源区域限制，在 C 盘使用同一份 [.config/dotnet-tools.json](../../../.config/dotnet-tools.json) 还原工具并执行工作流的报告脚本。原始日志和报告位于本地 `artifacts/tier1-ci-1214/`。

## GitHub

- **PASS**。actionlint 1.7.9 校验 dotnet-ci 通过。[Dependabot](../../../.github/dependabot.yml) 通过 [SchemaStore 校验](https://json.schemastore.org/dependabot-2.0.json)，已核对三个生态的清单位置和分组。每周一检查 NuGet、GitHub Actions 和文档站 pip 依赖。EF 相关包与 Roslyn 各自成组，其他 NuGet 次版本和补丁合并，主版本单独评审。文档站脚本内固定哈希的 Mermaid 不在 pip 清单中。
- **PASS**。GitHub [首次设置运行](https://github.com/MarsonShine/MS.Microservice/actions/runs/49234558566) 成功。API 回读为 `configured`、`csharp`、`default`、`weekly`。分析 2390990687 对应远端提交 `076c930`，共 52 条规则。[代码扫描页](https://github.com/MarsonShine/MS.Microservice/security/code-scanning) 当时有 4 条高危和 2 条中危开放告警，尚未逐条核实。
- **待远端验证**。本地验收阶段未提交、推送、发布或运行完整 GitHub Actions 工作流。未重跑容器和外部服务集成检查。未改动基准实现、旧事件总线或 EF Core 版本。
