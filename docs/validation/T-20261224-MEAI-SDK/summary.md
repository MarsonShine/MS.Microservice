# MEAI 与 OpenAI SDK 验收

## P2.1　按可观察行为判定

2026-12-24。生产基线 `699a83d`，本阶段只改测试和文档。Windows、.NET SDK 11.0.101、Release、net11.0。使用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`，合成消息、假凭据及本地处理器。没有云端请求。[P2 原记录](../T-20261224-MEAI/summary.md)保留当时的候选和结论。

### 如何解释 P2 的 13 个流式失败

以 `p2/sdk4.log` 中 [ChatProtocolTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests/ChatProtocolTests.cs) 的 S 组数据行为单位。分类不改变历史结果。

| 场景 | 行数 | 复核结论 |
|---|---:|---|
| S01/S05 分片和尾部用量 | 1 | 旧断言要求恰好两条更新。正常的独立用量帧也要接受。现在检查顺序拼接的文字、结束原因、用量、路由信息和一次成本报告 |
| S02 两种完成依据 | 2 | 仅 DONE 及 EOF 前无空行的 length 样本缺少可见终态。项目承诺接受这两种输入，保留回归 |
| S03/S04/S05 截断和错误 | 7 | 空流、心跳、部分文本、无效 choice、顶层错误、choice 错误和 error 结束原因均须失败。错误分类、请求号、不重放仍为必要条件 |
| S05 JSON 破损 | 1 | 精确匹配异常类型排除了合法的 JsonException 子类。允许子类，仍要求失败且无重试 |
| S06/T04 取消和超时 | 2 | 旧测试等待特定读取重载进入，未证明实际的网络行为。现在先交付首段再阻塞，覆盖两种异步读取入口，检查取消、超时、释放和后续调用 |
| 合计 | 13 | 2 项断言过严，2 项等待点未就绪，9 项涉及完成或故障处理。最后一组需逐条验证接入方案 |

### 25 个场景的执行入口

详细期望见[协议矩阵](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#protocol)。各项在各自支持的端点上执行，不将 SDK 特征测试通过当成生产替换通过。

| 编号 | 端点和测试 | 检查内容 |
|---|---|---|
| C01～C05 | OpenAI · ChatProtocolTests、SdkChatParityTests | 路由、消息、精度、严格 Schema、无效输入零发送、单一输出上限。普通请求允许省略等价的 stream=false |
| C06～C08 | OpenAI · ChatProtocolTests、OpenAIChatProviderTests | 缺失与矛盾用量、溢出、两种 ID、200 中的错误、非成功状态及重试分类 |
| S01～S05 | OpenAI · ChatProtocolTests、OpenAIChatProviderTests、SdkChatParityTests | 分片文本、尾部用量、仅 DONE 与空流、截断和错误。原生和 MEAI 使用同一输入，另核验生产端点 |
| S06 | OpenAI 和共享传输 · ChatProtocolTests、AIResponseBudgetTests、AIConcurrencyLeaseTests | 首段、取消、超时、提前结束与清理异常 |
| R01～R05 | Azure Responses · AzureResponsesChatTests | 完整输入、格式、增量和终态、拒答及错误。仅 DONE 为失败 |
| T01～T03 | Chat 和共享传输 · ChatProtocolTests、AIHttpExecutionTests、AIResponseBudgetTests | 每次发送、重试、字节及字符预算 |
| T04～T05 | 宿主 · AIProviderConcurrencyTests、AIProductionPipelineTests、ChatProtocolTests | 跨能力并发、限流熔断、输入隔离和一次报告 |
| T06 | Agent · ModelBoundaryTests、ChatProtocolTests | 307、发送证据、未知用量和预算，不得隐式重发 |

仓库生产调用点未发现依赖 OpenAI 固定更新数量的业务消费者。`RoutingAIChatClient` 按更新读取 `UsageContent`，`AIProductionPipeline` 在枚举结束或释放时报告。外部应用未逐个验证，保留 README 已承诺的完成信号、场景精度和异常分类。

### 验证方法与结果

按[规划中的 Release 命令](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#verification)构建。使用专用临时库，先执行 `build/test-agent-harness-postgres.ps1`，再执行 AI 全量。以下路径相对于本地 `artifacts/meai-20261224/p21/`。日志、程序集和测试库不入库。

- 仅在隔离输出中对共享基类的副本注入六种缺陷。把断流判为成功、重复输出、隐式重发、无用量返回零、反转 strict、漏发 JSON 模式上限。17 个选定样本中 13 个按预期失败，4 个不受影响。见 `faults/test.log`。还原正常构建后核对生产与测试目录中的 Core DLL 一致，且与故障版本不同。
- `contracts/` 的 OpenAI 测试通过 106/106。ChatProtocolTests 按测试名首个编号分组，C 27 项、S 14 项、T 18 项，另有 8 项 SDK 特征对照。首段之后取消和超时均释放名额。新增 429 握手重试和结束原因之后的错误，后者只能报告失败。
- 环境限制单列。沙箱 NuGet TLS 失败、VSTest 无法连接 testhost，改用宿主还原及运行。Docker 未启动，使用仅监听本机的隔离 PostgreSQL。没有修改公共 API、发布版本、固定 API 基线或生产实现。
- Release 构建无警告和错误。PostgreSQL 17.12 连续迁移两次后恢复 9/9（保留在 `recovery-final.log`）。随后 AI 全量 549/549，含恢复 9 项，无跳过，见 `final/`。改动测试的格式检查通过，见 `format.log`。

## P2.2　OpenAI Chat Completions 接入 SDK 和 MEAI

2026-12-24。以 P2.1 的 `37de6ea` 为对照，候选为本节随附的 P2.2 提交。与 P2.1 使用相同的 .NET、SDK、MEAI 版本及离线测试装置。后文日志路径相对于本机 `artifacts/meai-20261224/p22/`。未向模型服务发出真实请求，未测云端可用性、供应商计价或生产性能。

**阶段结论为 PASS。** [普通与流式调用](../../../MS.Microservice.AI/src/MS.Microservice.AI.OpenAI/OpenAIChatProvider.cs)都走官方 `ChatClient.AsIChatClient()`。直接检查生产入口返回的 `ChatCompletion` 和 `StreamingChatCompletionUpdate`，以及实际发送的请求。OpenAI 不再继承手写协议解析器。Azure Chat Completions、DeepSeek 和 Qwen 仍有实际调用者，和 OpenAI 共用[执行层](../../../MS.Microservice.AI/src/MS.Microservice.AI.Core/ChatCompletionsProviderBase.cs)。没有备用客户端、双注册或切换开关。

### 哪些差异需要扩展

| 用例 | 原始差异或故障 | 处置和验收证据 |
|---|---|---|
| C01～C05 | MEAI 可能调整 Schema，float 无法精确表达配置中的 `1.99999999`。显式传入 Text 还会发送格式字段 | 保留角色和顺序，拒绝不支持的角色。原生选项保留可选字段和 strict。采样精度需要时才用 SDK 实验性 `Patch`。输出上限指定 128 时只发送 `max_completion_tokens`。降级到普通文本时省略 `response_format`。原 Agent 格式断言 6 项先失败，再全部通过，见 `boundary1.log`、`regression-green.log` |
| C06～C07、S05、T06 | 上游未给出结束原因时 SDK 返回 stop。计数溢出抛出 `FormatException`，Agent 已发送计数从 1 变为 0。顶层及首选项中的错误可能被映射丢弃 | [传输层](../../../MS.Microservice.AI/src/MS.Microservice.AI.OpenAI/OpenAIChatTransport.cs)在 SDK 前检查受限正文或当前帧，不创建第二份消息模型。保留空结束原因和空用量。溢出走带 HTTP 状态的 JSON 失败路径，Agent 确认发送，费用不退。正文报错不交付同帧文字。见 `first.log`、`regression-red.log` 及 `regression-green.log` |
| C08、S04、T06 | 明确拒答同时包含合法读取提案时，测试 Agent 仍执行读取并接受结果 | 读取 SDK 原生拒答字段和 MEAI 过滤结束原因。同帧文字交付前抛出非瞬时的 `AIContentSafetyException`。上游 200 和请求号保留，工具调用为 0，已发送为 1。见 `refusal-red.log` 和 `refusal-fixed.log` |
| S01～S06、T03 | 仅 DONE 和空流可能产生相同的 SDK 更新，MEAI 可能在后续更新中重复结束原因 | [行读取](../../../MS.Microservice.AI/src/MS.Microservice.AI.OpenAI/OpenAIChatStream.cs)先检查注释、空白及数据行上限，再逐条交给 SDK。无末尾空行的 length 成功，截断失败。正常文本即时交付，尾部用量 2/1/3 只计一次，冲突失败。验证 2 万汉字及 emoji 跨多次读取、取消、超时、提前退出和二次清理失败，见 `boundaries.log` |
| T01～T06 | SDK 的默认超时、重试及 HTTP 重定向可能越过宿主控制 | 复用命名客户端，SDK 关闭额外超时与重试。503 连续失败发送 3 次，429 后成功发送 2 次，Agent 收到 307 只发 1 次。流式只重试握手。成功和失败正文按实际字节限额读取，并发名额覆盖重试和整个枚举。媒体、限流、熔断和一次性成本报告通过 |
| R01～R05、P4 | 需要确认共用执行层未影响其他 API、出题或 Agent | Azure Responses 21/21，Azure 两组聊天路由 10/10、7/7，出题 29/29，Agent 模型边界 43/43。Schema、JSON、JSON 各一次的三步决策、未报告用量及预算检查均保留 |

### 可复核结果

- **AI 全量 PASS**。Release 构建无警告和错误。专用 PostgreSQL 17.12 连续迁移两次，恢复 9/9。随后八个项目 566/566，含恢复 9 项，无跳过。数据库已关闭。见 `build-final.log`、`recovery-final.log`、`final/`。
- **OpenAI PASS**。121/121。按首个编号归类有 C 34 项、S 20 项、T 19 项。另有 SDK 特征 8 项、生产调用类型 1 项、Provider 23 项、媒体 15 项。分类用于定位报告，C08 等用例也覆盖流式。
- **故障对照 PASS**。在隔离构建中对 OpenAI Provider 副本注入与 P2.1 相同的六种故障。补齐独立目录缺失的引用程序集和分析器后，17 个样本的测试名及结果逐项匹配。13 项按预期失败，4 项不受影响。生产及正常测试目录未被故障 DLL 覆盖。见 `faults/build3.log` 和 `faults/trx/`。
- **宿主和构建 PASS**。根解决方案、Azure Lab 和 AI Benchmarks 的 Release 构建通过。教育图像 290/290、Agent 示例 58/58、架构 46/46。构建布局检查通过，9 个 C# 文件的格式检查通过。见 `build-root.log`、`samples/`、`layout.log`、`format-final.log`。
- **七包对照 PASS**。P2.2 对 P2 的七组 ApiCompat 检查均通过。发布包和 12 个生产项目的依赖图中，只有 OpenAI 引用 SDK 及其 MEAI 适配。独立应用仅从本地包和缓存还原，七个 AI 程序集与 Release 产物哈希一致。普通和流式各发送一次。P1 预先编译的注册程序加载同一版 OpenAI 程序集，六项服务都只注册一次，自动重定向关闭。该程序只覆盖注册路径。见 `package-api.json`、`SDK-dependencies.log`、`consume.log` 和 `registration.log`。
- **固定历史 API 门禁 FAIL**。检测器自测通过。以 `3a48c1b` 为基线运行 `validate-api-compatibility.ps1 -Modules MS.Microservice.AI.Core`，在 Abstractions 停止。CP0001 有 7 项，CP0002、CP0006 各 3 项。逐条对照与 P2 一致。从 P1 以前的版本升级仍需迁移旧接口。未调整版本、基线或抑制规则。见 `api-self.json`、`ci-api.json` 和 `ci-api.log`。
- **全仓测试 FAIL**。根解决方案按 CI 覆盖率配置运行，55 份 TRX 共 4,314 项通过、13 项失败、169 项跳过。10 项 HTML 渲染超时和 3 项 SMTP 测试证书访问失败与 P2 的用例名及错误信息逐条匹配，未新增失败。两个项目均无 AI 依赖，自 P2 以来源码和包声明未变。见 `root-tests/` 和 `root-tests-summary.json`。
- **跳过项复核**。全仓单次运行未配置专用库，较 P2 多跳过 9 项 PostgreSQL 测试。按名称核对，这 9 项在 AI 全量和使用相同覆盖率设置的专用库补测中都通过。另 160 项与 P2 一致，仍计为跳过。见 `root-postgres/`。没有启动容器集成、外部部署或发布流程。
- **依赖审核**。NuGet 清单首次查询因 TLS 中断失败。用仓库的 `nuget.config` 重试成功。138 个项目只报告既有的 `MS.Microservice.StringSyntax.Analyzers` 引用 `System.Text.Json 7.0.3`，AI 项目没有列出告警。另用 NuGet 官方公告与本机 `NuGet.Versioning` 对照各项目实际还原的包，结果一致。见 `audit.json`、`audit-retry.json` 和 `advisories.json`。

### P3 是否值得继续

建议只启动 **Azure Chat Completions 的独立验证**。P2.2 证明了 SDK 与 MEAI 可以一起处理普通和流式请求，但仍需要对受限正文和每个数据帧额外做一次检查。先验证 [Azure 的部署选择](../../../MS.Microservice.AI/src/MS.Microservice.AI.Azure/AzureDeploymentRouter.cs)、`api-key`、路径和两种 Token 上限能否保持一致，并确认新路径能直接使用公共执行层。若需要复制整个传输或解析流程，保留 Azure 当前单一实现并记录失败样本。

[Azure Responses](../../../MS.Microservice.AI/src/MS.Microservice.AI.Azure/AzureResponsesChatAdapter.cs) 的完成条件与 Chat Completions 不同，不能继承仅 DONE 成功的规则。DeepSeek 和 Qwen 需分别核实端点、模型、上限字段与错误格式。自定义 OpenAI 地址必须能接受 `max_completion_tokens`。本次没有验证真实云端，也未实施 P3。
