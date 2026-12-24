# MEAI 与 OpenAI SDK 验收

## P2.1　按可观察行为判定

2026-12-24。生产基线 `699a83d`，本阶段只改测试和文档。Windows、.NET SDK 11.0.101、Release、net11.0。使用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`，合成消息、假凭据及本地处理器。没有云端请求。[P2 原记录](../T-20261224-MEAI/summary.md)保留当时的候选和结论。

### 如何解释 P2 的 13 个流式失败

以 `p2/sdk4.log` 中 [ChatProtocolTests](../../../MS.Microservice.AI/test/Shared/ChatProtocolTests.cs) 的 S 组数据行为单位。分类不改变历史结果。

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
| C06～C07、S05、T06 | 上游未给出结束原因时 SDK 返回 stop。计数溢出抛出 `FormatException`，Agent 已发送计数从 1 变为 0。顶层及首选项中的错误可能被映射丢弃 | [传输层](../../../MS.Microservice.AI/src/Shared/OpenAIChat/OpenAIChatTransport.cs)在 SDK 前检查受限正文或当前帧，不创建第二份消息模型。保留空结束原因和空用量。溢出走带 HTTP 状态的 JSON 失败路径，Agent 确认发送，费用不退。正文报错不交付同帧文字。见 `first.log`、`regression-red.log` 及 `regression-green.log` |
| C08、S04、T06 | 明确拒答同时包含合法读取提案时，测试 Agent 仍执行读取并接受结果 | 读取 SDK 原生拒答字段和 MEAI 过滤结束原因。同帧文字交付前抛出非瞬时的 `AIContentSafetyException`。上游 200 和请求号保留，工具调用为 0，已发送为 1。见 `refusal-red.log` 和 `refusal-fixed.log` |
| S01～S06、T03 | 仅 DONE 和空流可能产生相同的 SDK 更新，MEAI 可能在后续更新中重复结束原因 | [行读取](../../../MS.Microservice.AI/src/Shared/OpenAIChat/OpenAIChatStream.cs)先检查注释、空白及数据行上限，再逐条交给 SDK。无末尾空行的 length 成功，截断失败。正常文本即时交付，尾部用量 2/1/3 只计一次，冲突失败。验证 2 万汉字及 emoji 跨多次读取、取消、超时、提前退出和二次清理失败，见 `boundaries.log` |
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

### P2.2 结束时对 P3 的建议

建议只启动 **Azure Chat Completions 的独立验证**。P2.2 证明了 SDK 与 MEAI 可以一起处理普通和流式请求，但仍需要对受限正文和每个数据帧额外做一次检查。先验证 [Azure 的部署选择](../../../MS.Microservice.AI/src/MS.Microservice.AI.Azure/AzureDeploymentRouter.cs)、`api-key`、路径和两种 Token 上限能否保持一致，并确认新路径能直接使用公共执行层。若需要复制整个传输或解析流程，保留 Azure 当前单一实现并记录失败样本。

[Azure Responses](../../../MS.Microservice.AI/src/MS.Microservice.AI.Azure/AzureResponses.cs) 的完成条件与 Chat Completions 不同，不能继承仅 DONE 成功的规则。DeepSeek 和 Qwen 需分别核实端点、模型、上限字段与错误格式。自定义 OpenAI 地址必须能接受 `max_completion_tokens`。P2.2 没有验证真实云端，当时尚未实施 P3。

## P3　Azure Chat Completions

2026-12-24。对照 `e4080b0`（P2.2），以本记录所在的 P3 提交为候选。Windows、.NET SDK 11.0.101、Release、net11.0。测试使用合成消息、假凭据、受控 HTTP 传输及专用本地 PostgreSQL。证据目录为 `artifacts/meai-20261224/p3-chat/`，没有调用云端部署。

### 选择和边界

微软的 [Azure v1 SDK 说明](https://learn.microsoft.com/en-us/azure/foundry/openai/supported-languages) 给出了使用 OpenAI .NET `ChatClient` 的方式。[Chat 协议](https://learn.microsoft.com/en-us/rest/api/microsoft-foundry/azureopenai/chat?view=rest-microsoft-foundry-2024-10-21) 允许使用 `api-key`。本次使用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`，普通和流式调用都经 `AsIChatClient()`。命名客户端关闭自动重定向，SDK 重试次数为零，每次发送由 `AIHttpExecution` 控制。Azure 各操作共用的命名客户端改为由已配置的时限控制，超过 100 秒的配置不再提前被默认值截断。

[AzureChatProvider](../../../MS.Microservice.AI/src/MS.Microservice.AI.Azure/AzureChatProvider.cs) 在分派时选择部署，保留云配置优先级和独立的候选数组配置。移除了旧 Chat Completions 适配器和注册。Azure 和 OpenAI 两个项目直接编译[同一份内部源码](../../../MS.Microservice.AI/src/Shared/OpenAIChat/)，各自独立打包。DeepSeek 和 Qwen 仍需原 HTTP 实现，仅移除其中专为 Azure 增设的路由和 Token 分支。Responses、媒体协议及 Agent 内核未改。

### 协议和回归

| 验证项 | 预期及实测 |
|---|---|
| 改造前后 | 旧实现运行扩展后的 Azure 测试，138/148。两种重试在资源禁用后换到了备用资源，4 项拒答、2 项冲突证据和 1 项未知角色未按预期失败。另 1 项 SDK 生产入口测试在检查命名客户端时限时失败。迁移后原 148 项全部通过，并新增 1 项跨能力测试。见 `base-azure/`、`candidate2-azure/` 和 `protocol-delta.json` |
| 普通调用 C01～C08 | 一次请求返回 SDK `ChatCompletion`。验证模型与别名、角色、精度、JSON Object 和原始 Schema。未设置上限时省略该字段，配置后恰好发送一个。请求使用所选部署名和单一 `api-key`，无 Bearer。无映射和无效配置零发送。拒答或 200 错误不交付答案，保留状态和请求号。401 仅发一次，Trace 日志中可见请求头名称，未出现合成密钥、请求正文或错误正文。见 `trace-azure.log` |
| 流式调用 S01～S06 | 一次请求返回 SDK `StreamingChatCompletionUpdate`。验证 Azure 的空过滤帧、UTF-8 分片、`apim-request-id`、尾部用量 2/1/3 和唯一完成。单独 DONE 或有效结束原因可完成。无标记截断、冲突、错误、拒答不会产生成功结果或重播。取消、超时及提前退出后均可复用名额 |
| T01～T05 | 持续 503 配置两次重试时发 3 次。429 后成功发 2 次。普通请求和流式握手重试均固定原目标和正文，下一次调用才选择备用部署。正文、错误和行限额在边界生效。并发上限为 1 时，取消等待 TTS 不释放聊天流的名额。验证限流、熔断和报告器失败 |
| T06、P4 | 同一容器注册两家 Provider，普通调用与 Azure Agent 使用相同模型别名。Agent 遇到断连、重定向、503、缺失用量和拒答均只发 1 次。断连保留预留，其余确认已发。均按 1 次未报告用量计费，工具调用为零。模型边界 48/48，出题模块 29/29 |
| 升级注意事项 | SDK 自定义认证构造函数 `OPENAI001` 和字段补丁 `SCME0001` 仍为实验性扩展。前者保持 `api-key`，后者用于指定的 `max_tokens` 和无法无损转为单精度的采样值。[最小输入和复验用例](../../../MS.Microservice.AI/docs/azure-configuration.md) |
| 故障对照 | 在独立目录对两版分别注入忽略截断、重复首块、重复发送、伪造零用量、反转 strict 和漏发上限。17 项结果逐项一致，13 项按预期失败，4 项未受影响。见 `faults-base/trx/`、`faults-final/trx/` |

### 验收结果

- **AI 全量 PASS**。八个项目 649/649，无跳过。P2.2 的 566 个测试名和结果均保留。新增 75 个共用契约用例、3 个 Azure 路由与并发用例、5 个 Agent 用例。专用 PostgreSQL 17.12 连续迁移两次，恢复 9/9，独立数据库已关闭。见 `build-final.log`、`recovery-final.log` 和 `final/`。
- **Provider PASS**。Azure 149/149，其中共用协议 75 项（按首个编号为 C 34、S 20、T 19，另 2 项验证 SDK 类型和拒绝不支持的输入），部署与云配置 20 项，Responses 21 项，媒体 33 项。OpenAI 121/121。见[协议用例](../../../MS.Microservice.AI/test/Shared/ChatProtocolTests.cs)、[Azure 入口](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureChatProtocolTests.cs) 和[部署测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureChatRoutingTests.cs)。
- **包与依赖 PASS**。七包相对 P2.2 的 ApiCompat 使用独立目录强制执行，7 份日志均确认通过。12 个生产项目仅 Azure 和 OpenAI 引用 SDK 及其适配包。七包消费程序逐一对照 Release 程序集哈希，旧版 OpenAI 注册程序加载成功。只安装 Azure 包的应用重复注册两次，各服务仍只有 1 份，普通和流式各发 1 次，只有 Azure、Core 和 Abstractions 三个 AI 程序集。另在普通请求暂停时完成另一资源的流式调用，凭据、格式、上限、消息和响应标识各自独立。见 `api-run-*/`、`package-api.json`、`sdk-dependencies.log`、`consume*.log`、`registration.log` 和 `concurrent-azure.log`。
- **Azure 调用方 PASS**。用 P2.2 Azure 包编译只调用公开接口的消费程序。保持调用方二进制哈希不变，再用 P3 的完整依赖图运行，核实加载了新的 Azure 程序集。注册、普通和流式各用例通过，普通响应包含 SDK `ChatCompletion`。只验证这些路径，部署时仍需还原新增依赖。见 `azure-binary.log`。
- **宿主与构建 PASS**。根解决方案 138 个项目、Azure Lab 和 AI Benchmarks 的 Release 构建均无警告和错误。教育图像 290/290，Agent 示例 58/58，架构 46/46。构建布局和 14 个变动 C# 文件的格式检查通过。见 `build-root.log`、`samples/`、`layout.log` 和 `format-final.log`。
- **历史 API 门禁 FAIL**。检测器自测通过。固定基线 `3a48c1b` 仍在 Abstractions 报 CP0001 7 项、CP0002 和 CP0006 各 3 项，逐条与 P2.2 相同。未变更历史基线和诊断规则。见 `api-self.json`、`ci-api.json` 和 `ci-api.log`。
- **依赖核验**。NuGet 首次查询因连接提前关闭而失败，重试成功。138 个项目仅 `MS.Microservice.StringSyntax.Analyzers` 的 `System.Text.Json 7.0.3` 报出已有告警。用 NuGet 公告数据与已还原的包版本逐一核对，结果一致。AI 项目没有列出告警。见 `audit-retry.json` 和 `advisories.json`。
- **历史快照 PASS**。用当前 Release 程序集分别恢复 `d2171a3` 和 `e2a2c8d` 的快照副本。两版的暂停、待批、已发出但未确认的写入、已完成四种状态均恢复为成功。版本号、调用次数和写入结果均与原记录一致，每个场景只产生一次写入效果。见 `snapshot-*/`。
- **全仓 FAIL**。55 份测试报告合计 4,406 项通过、13 项失败、160 项跳过。与 P2.2 相比，新增的 83 项均通过，原来跳过的 9 项数据库测试也已通过。没有减少用例或新增跳过项。失败的测试名与 P2.2 一致，分别为 10 项 HTML 渲染超时和 3 项 SMTP 证书访问失败。其中 4 项渲染超时的内部取消异常在 `TaskCanceledException` 与 `OperationCanceledException` 之间变化。这两个测试项目还原后的依赖图均不含 AI 模块。见 `root-tests.log`、`root-tests/` 和 `ci-comparison.json`。

**阶段结论**　Azure Chat Completions 通过 P3 离线验收。Azure Responses 的 21 项回归验证的是原有实现，SDK 迁移须另验 R01～R05 和 T 组。历史 API、全仓失败项、未运行的检查和依赖告警仍需在 P5 发布前处理。

单独复验 Azure 协议、部署、Responses 和媒体时，在仓库根目录运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests -c Release`。复验 Agent 模型边界时运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests -c Release --filter FullyQualifiedName~ModelBoundaryTests`。

## P3　Azure Responses

2026-12-24。基线 `8498d5c`，候选为本记录所在提交。Windows、.NET SDK 11.0.101、Release、net11.0。证据在 `artifacts/meai-20261224/p3-responses/`。测试使用合成消息、假凭据、受控 HTTP 传输及独立 PostgreSQL。没有向 Azure 发送请求。

### 实现与契约

普通和流式调用都经 [AzureResponses](../../../MS.Microservice.AI/src/MS.Microservice.AI.Azure/AzureResponses.cs) 调用 `OpenAI 2.15.0` 的 `ResponsesClient` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1` 的 `AsIChatClient(部署名)`。已删除旧适配器和注册。两种聊天协议共用请求执行、SDK 传输和选项处理。SDK 内部重试关闭。Responses 客户端及 MEAI 入口仍标有 `OPENAI001`，采样精度补丁使用 `SCME0001`。升级时复查[失败样本和扩展说明](../../../MS.Microservice.AI/docs/azure-configuration.md)。

[Azure 协议](https://learn.microsoft.com/en-us/rest/api/microsoft-foundry/azureopenai/responses?view=rest-microsoft-foundry-v1)允许使用内容数组表示输入文本，输出消息必须有 `role: "assistant"`。旧测试直接把输入内容当作字符串，有些输出样本省略了角色。实测 SDK 会把无角色的输出当作未知消息，可能丢掉拒答。正常样本按协议补齐角色，另测缺失角色必须失败。响应字段检查只补足 SDK 映射后无法辨别的缺失、冲突与错误证据。

### 验收矩阵

[普通与流式协议测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs)、[Responses 传输测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureResponsesTransportTests.cs) 和[共享传输测试](../../../MS.Microservice.AI/test/Shared/ChatTransportTests.cs)通过生产注册进入真实 SDK，在 HTTP 处理器处替换网络。

| 编号 | 结果 | 预期与实测 |
|---|---|---|
| R01 | PASS | 普通与流式均返回原生 SDK 对象，发送到所选部署的 `/openai/v1/responses`，仅用资源的 `api-key`。保留完整历史、角色和顺序，`store=false`，使用 `max_output_tokens`，无隐式会话。未知角色零发送 |
| R02 | PASS | 纯文本省略格式。JSON Object 与具名 Schema 使用 `text.format`，保留原始约束、可选字段和两种 strict 取值。上游不支持格式时报告标准异常 |
| R03 | PASS | 多条消息按输出顺序拼接。已有增量时不重播，无增量时从终态补发。回复“你好”只出现一次，结束原因为 stop，用量 2/1/3，物理发送一次 |
| R04 | PASS | `max_output_tokens` 结束为 length，终态用量合计 5。过滤返回内容安全错误。无终态 EOF、仅 DONE、状态冲突、未知状态或超限均失败。多行事件连同分隔符计入预算 |
| R05 | PASS | 识别失败事件、错误码、拒答增量和终态拒答，区分限流、非法请求、内容过滤及上游故障。200 响应即使没有请求号也保留状态码。损坏正文、缺失字段和计数溢出不能成功。已交付文字后不重发 |
| T01 | PASS | 持续 503 发送 3 次，429 后成功 2 次，普通请求及流式握手重试正文和目标相同。验证 Retry-After 秒数及日期。401 只发一次，主动取消不重试 |
| T02 | PASS | 成功和错误正文按实际字节限额，涵盖虚假的长度头、预缓冲内容和流式握手失败。精确边界通过，超出 1 字节时一次发送后返回不可重试错误 |
| T03 | PASS | 数据、注释、空白都在忽略或解析前限长，行与合并事件分别验证边界。分片读取可在上游结束前交付首段 |
| T04 | PASS | [部署与并发测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureChatRoutingTests.cs)以并发上限 1 运行。取消等待 TTS 不会释放聊天流名额。流式取消、超时和提前释放后可继续调用 |
| T05 | PASS | 限流或熔断后零发送。重试只报告一次，报告器抛错不改变结果。关闭报告后零上报，主动取消不计熔断失败 |
| T06 | PASS | [Agent 模型边界](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)同容器运行普通与 Agent 客户端。Responses 的断连、重定向、503、未报用量、拒答和损坏正文均只发一次，工具调用为零。断连保留预留，其余确认已发，均记录一笔未报告用量的费用。请求体不含普通调用的提示词 |

### 对照与回归

- 旧 Azure 测试 149/149。扩展后的 36 项定向测试在旧版失败 23 项，包括 SDK 类型和输入形态变化，以及 HTTP 状态丢失等行为差异。新路径初次扩展测试暴露了测试宿主缺少场景映射，修正后仍有 6 项失败。原因包括浮点舍入、未知角色和缺失输出字段。见 `baseline/`、`red/`、`expanded/` 和 `transport3/`。
- 初次故障试验在首段重复发出增量，遮蔽断流检测。修正注入位置后，基线与候选的正常副本均通过 8/8。分别注入终态重复文本、漏报用量、截断误判、忽略拒答和放宽事件限额，两版均准确检出 5 项，另 3 项通过。见 `mutations-d0e71315af6c43928115d73ab699a773/`。
- 七个 AI 包对照上一阶段的本地包执行 ApiCompat，通过 7/7。逐一核对上阶段包哈希，以及候选包、Release 输出与测试目录中的程序集哈希。独立应用仅引用 Azure 包，重复注册仍各有一个服务，重定向关闭，两个资源分别完成普通和流式调用，各发一次。见 `packages-*/`、`package-api.json` 和 `consume-azure-host.log`。
- AI 解决方案 Release 构建零警告、零错误，8 个项目 706/706，无跳过。相对 649 项的上一阶段，按测试方法统计没有减少，净增 57 项。Azure 199/199，其中 Responses 协议 41 项、传输 28 项。OpenAI 122/122。Agent 模型边界 54/54。独立 PostgreSQL 17 连续迁移两次，恢复 9/9，已关闭实例。见 `ai-build.log`、`run-ecadfd94c539429ea13667132ed1c0a0/`。
- Agent 示例 58/58、教育图像示例 290/290、架构 46/46。Azure Lab、AI Benchmarks 编译通过，没有调用真实服务或测量性能。变动源码格式、输入哈希、文档链接和 Git 空白检查通过。见 `samples/`、`format.log`、`verified-inputs.txt`。

**阶段结论**　R01～R05、T01～T06 离线通过。没有实施 DeepSeek 或 Qwen 迁移。本阶段未重跑全仓、固定历史 API 基线和发布检查，上一阶段记录的发布问题仍待处理。

在仓库根目录运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests -c Release` 复验两个协议、云路由、媒体和共享传输用例。运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests -c Release --filter FullyQualifiedName~T06_Azure` 复验两个协议的 Agent 请求边界。

## P3　DeepSeek Chat Completions

2026-12-24。基线 `0ab23e7`，候选为本节所在提交。Windows、.NET SDK 11.0.101、Release、net11.0。[DeepSeek](../../../MS.Microservice.AI/src/MS.Microservice.AI.DeepSeek/DeepSeekChatProvider.cs) 通过 [BearerChatProvider](../../../MS.Microservice.AI/src/Shared/BearerChatProvider.cs) 和 [OpenAIChatCompletions](../../../MS.Microservice.AI/src/Shared/OpenAIChat/OpenAIChatCompletions.cs) 接入 [DeepSeek 兼容协议](https://api-docs.deepseek.com/zh-cn/api/create-chat-completion/)。普通与流式入口使用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1` 的 `ChatClient.AsIChatClient()`。使用合成消息、假凭据、受控 HTTP 和独立 PostgreSQL，证据在 `artifacts/meai-20261224/p3-deepseek/`。

### 协议和治理

[DeepSeek 入口测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.DeepSeek.Tests/DeepSeekChatProviderTests.cs)通过生产 DI 共用 [C、S 组](../../../MS.Microservice.AI/test/Shared/ChatProtocolTests.cs)及 [T 组](../../../MS.Microservice.AI/test/Shared/ChatTransportTests.cs)。可运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.DeepSeek.Tests -c Release`。Agent 单独运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests -c Release --filter FullyQualifiedName~ModelBoundaryTests`。

| 编号 | 结果 | 已验证的行为 |
|---|---|---|
| C01～C05 | PASS | 默认 POST 至 `https://api.deepseek.com/chat/completions`，自定义路径、Bearer、附加头、场景、显式模型和消息顺序正确。普通和流式均只发 `max_tokens=128`。验证采样精度、JSON Object、具名 Schema 的可选属性及两种 strict 值。未知角色、无效输入和结构化流式零发送 |
| C06～C08 | PASS | 保留正文 ID、响应头请求号、实际模型和缺失用量，计数溢出失败。只取答案正文，含推理 Token 的样本保留用量 6/5/11。HTTP 200 的错误或生成中断返回非瞬时 `ProviderUnavailable`，无效 choice 返回 `ResponseInvalid`。拒答和过滤不交付同帧内容。400、401、403、429、5xx 分别按错误语义处理 |
| S01～S03 | PASS | 分片 UTF-8、心跳、空增量和末行无换行符均覆盖。尾帧 2/1/3 只计一次，冲突失败。只有 `[DONE]` 的流也能结束，只有 `length` 时保留该原因。无结束信号的空流、心跳和文本后断开均失败 |
| S04～S06 | PASS | 已交付的“好”保留一次，中断帧的文字不交付，不重试。损坏 JSON、无效 choice、用量溢出和拒答均不确认完成。取消与超时分类正确，释放失败不覆盖前序错误，提前退出后名额可复用 |
| T01～T03 | PASS | 持续 503 发送 3 次，429 后成功发送 2 次，握手重试保持地址和正文。验证 Retry-After 秒数与日期、取消和零重试。按实际字节与字符检查成功、错误和流式行预算，含虚假长度、预缓冲、注释和空白 |
| T04～T05 | PASS | 单并发流占用名额，取消等待者不误放行。DeepSeek 只提供聊天，真实注册下 TTS 请求在发送前拒绝，四种媒体配置均被校验拒绝。熔断和限流拒绝后零发送，重试只报告一次，报告器失败不影响结果 |
| T06 | PASS | 真实 HTTP 处理器在模拟 307 时只建立 1 次连接。普通 OpenAI 和 DeepSeek Agent 互不串用凭据与提示词。断连、重定向、503、无用量、拒答和两种中断均只发 1 次，工具调用 0 次。断连保留预留，其他情况确认已发，均按 1 次未报告用量计费 |

### 对照与回归

- 基线原测试 10/10。替换 4 个旧测试入口，用实际注册验证端点、格式、流和 TTS 拒绝。扩展后旧路径 77/89，Agent 定向 5/8，发现 307 二次连接及拒答、中断仍能执行工具。直接接入 SDK 后 85/89，两个供应商中断原因在普通和流式均触发 `ArgumentOutOfRangeException`。在 [Inspect](../../../MS.Microservice.AI/src/Shared/OpenAIChat/OpenAIChatTransport.cs) 补充生成失败判断后通过 89/89。对照见 `baseline-host/`、`red2/`、`red-agent2/`、`sdk-only/` 和 `guard/`。
- 基线和候选各自独立构建，17 个正常样本均通过。注入漏发上限、反转 strict、重复发送、截断误判、重复文本、伪造零用量六类故障，两版均检出相同的 13 项，另 4 项正常。部分参数化用例的名称被截短，按 TRX 用例 ID 和名称逐项核对。见 `mutations-4f9e6111c44e4288ae9a32578348fb9c/compare.log`。
- AI Release 构建零警告、零错误，793/793，无跳过。DeepSeek 按首个编号统计 C 39、S 21、T 21 项，另有 8 项 SDK、输入和能力检查。Agent 模型边界 62/62，出题 29/29。隔离 PostgreSQL 17 连续迁移两次，恢复 9/9，已关闭实例。示例和架构 394/394，Azure Lab、AI Benchmarks 编译通过。见 `run-5048010dcb0942fd96f61f92a7114340/`、`samples/` 和 `acceptance-counts.log`。
- 七包相对上一阶段 ApiCompat 7/7，已核对包、构建和测试目录中的程序集哈希。仅引用 DeepSeek 包的独立应用重复注册后只有一份聊天服务。旧应用程序二进制不变，在完整新依赖图下运行，与重编译版本均取得 SDK 普通与流式响应，每项 1 次发送。见 `package-api.json`、`verified-inputs.txt` 和 `consumer-1a48bceabd6a44ad91e31ac698fd357b/`。

**阶段结论**　C01～C08、S01～S06、T01～T06 离线通过。仅验证客户端发送 Schema 的行为，未向 DeepSeek 发出真实请求。SDK 字段补丁仍为实验性 API。Qwen 当时仍使用旧聊天实现。P5 全仓及固定历史 API 发布门禁未在本阶段重跑。

## P3　Qwen Chat Completions

2026-12-24。基线 `5d2b424`，候选为本节所在提交。Windows、.NET SDK 11.0.101、Release、net11.0。[Qwen](../../../MS.Microservice.AI/src/MS.Microservice.AI.Qwen/QwenChatProvider.cs) 沿用 DeepSeek 阶段的 Bearer 入口、OpenAI SDK 2.15.0 和 MEAI 11.0.1，通过 `ChatClient.AsIChatClient()` 访问[百炼兼容端点](https://help.aliyun.com/zh/model-studio/qwen-api-via-openai-chat-completions)。使用合成输入、可控 HTTP 和独立 PostgreSQL，证据在 `artifacts/meai-20261224/p3-qwen/`。

### 协议、治理与媒体

运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.Qwen.Tests -c Release`。[Qwen 入口测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Qwen.Tests/QwenChatProviderTests.cs)通过生产注册执行共享 C、S、T 组。Agent 另按上节的 `ModelBoundaryTests` 命令运行。

| 编号 | 结果 | 已验证的行为 |
|---|---|---|
| C01～C05 | PASS | 默认 POST 至 `https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions`，自定义地址保留前缀。验证 Bearer、附加头、路由、模型、消息顺序和采样参数。普通与流式只发 `max_tokens`。JSON Object、具名 Schema、strict 两种取值和可选属性均保真。无效输入及结构化流式零发送 |
| C06～C08 | PASS | 保留正文 ID、实际模型、`x-dashscope-request-id` 及缺失用量。正文不包含 `reasoning_content`。拒答、过滤、200 错误和异常 choice 均失败。按[供应商错误码](https://help.aliyun.com/zh/model-studio/error-code)识别嵌套和顶层内容审核失败，缺 message 时仍阻断。格式名称或 Schema 类型错误按无效请求处理，明确不支持格式参数才允许上层降级。四家共用反例 |
| S01～S03 | PASS | 分片中文、心跳、空增量、末行无换行符均覆盖。只输出“千问流式”，空 choices 尾帧的 8/3/11 统计一次，推理 Token 不重复加。冲突用量失败。区分 DONE、length 和无完成信号的断流 |
| S04～S06 | PASS | 损坏 JSON、拒答、过滤、用量溢出及流中错误均不确认完成，已交付文本不重放。验证取消、超时、提前释放与释放异常，不覆盖先前失败 |
| T01～T03 | PASS | 持续 503 发送 3 次，429 后成功共 2 次，握手重试保持请求一致。验证 Retry-After 两种表示、取消、零重试、成功与错误响应字节预算和 SSE 行限制，含虚假长度和预缓冲 |
| T04～T05 | PASS | 聊天与 TTS 共用单个并发名额，名称大小写不影响约束。取消等待者后第二个 TTS 须等到聊天流释放，随后只发送一次。限流和熔断拒绝零发送，重试只上报一次，报告失败不影响调用 |
| T06 | PASS | 默认处理器遇 307 只连接一次。同一容器中普通 OpenAI 与 Qwen Agent 的凭据、路径和提示词独立。断连、307、503、缺用量和拒答均只发一次，不执行工具。断连保留预留，其他请求确认已发，各记 1 次未报告用量 |
| 媒体 | PASS | 原有 [12 项媒体测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Qwen.Tests/QwenMediaProviderTests.cs)全部通过。语音、出图、multipart 编辑和参考图接口的协议保持不变。聊天与媒体共用命名客户端，默认禁止自动重定向，超时由模型配置控制 |

### 对照与回归

- 原测试 15/15。将旧的 3 项聊天测试换为实际 DI 入口并扩展后，旧路径 84/97，Agent 定向 13/15，发现 307 二次连接和拒答后仍执行工具。切换并修正错误分类后 97/97，其中聊天 85、媒体 12。按首个编号统计 C 41、S 21、T 21，另有两项输入或 SDK 检查。Agent 模型边界 68/68。见 `baseline/`、`red2/`、`red-agent/`、`switch/`、`agent-switch/`。
- 基线和候选独立运行相同的 17 项对照样本。正常时全通过，注入与上节相同的六类故障后，两版均检出相同的 13 项，4 项对照保持通过。见 `mutations-3cecd94b3a634605989a69fb027d1323/compare.log`。
- AI Release 构建零警告、零错误，890/890，无跳过，其中 DeepSeek 92、出题 29。隔离 PostgreSQL 17 连续迁移两次，恢复 9/9，实例已关闭。示例和架构 394/394，Azure Lab、AI Benchmarks 编译通过。见 `run-67a12fe664c5468aa9eecab1e41f7fbd/`、`samples/`、`acceptance-counts.log`。
- 七包相对上一阶段 ApiCompat 7/7，构建、包及测试目录的程序集哈希一致。独立应用只引用 Qwen 包，重复注册未产生重复服务。重编译应用、沿用旧应用二进制并完整更新依赖两种方式均通过，普通与流式各发送一次。见 `package-api.json`、`verified-inputs.txt`、`consumer-93b04c05d7f14714a809d1f1cec1cc5b/`。
- 同一应用并发调用 DeepSeek 和 Qwen，各发送 3 次，覆盖 200、400 和 SSE。区分凭据、附加头和正文，56 条详细日志未出现合成敏感标记。见 `logging-9e1aaeaa4ab9418e84fd49479045672c/`。

**阶段结论**　C01～C08、S01～S06、T01～T06 离线通过。未验证真实模型对 Schema 的支持。没有在线请求或 P5 发布门禁结论。此时旧聊天基类只剩 Core 并发测试使用，下一步将测试切换到生产 Provider 并删除旧实现。

## P3 收尾　删除旧聊天协议实现

2026-12-24。基线 `2ff4b1c`，候选为本节所在提交。Windows、.NET SDK 11.0.101、Release、net11.0。证据位于 `artifacts/meai-20261224/p3-chat-cleanup/`。

### 清理范围

- [Core 并发测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.Core.Tests/AIConcurrencyLeaseTests.cs)曾使用两种仅供测试的 Provider。现由 `AddOpenAI()` 注册聊天和 TTS 服务，注入受控 HTTP 响应和测试时钟。先运行 `dotnet test MS.Microservice.AI/test/MS.Microservice.AI.Core.Tests -c Release --filter FullyQualifiedName~AIConcurrencyLeaseTests`，9/9 通过。覆盖发送前异常、200 和 503 失败时释放异常的优先级、提前释放、取消等待与后续请求。见 `lease-provider/`。
- 删除 `OpenAICompatibleChatProviderBase.cs`，连同原有的 JSON 请求组装、响应类型和 SSE 解析循环一起移除。源码和项目配置中没有剩余引用。保留 [ChatCompletionsProviderBase](../../../MS.Microservice.AI/src/MS.Microservice.AI.Core/ChatCompletionsProviderBase.cs) 的并发、超时、重试和释放逻辑。SDK 接入仍需 [OpenAIChatStream](../../../MS.Microservice.AI/src/Shared/OpenAIChat/OpenAIChatStream.cs) 实施行预算并将结束信号交给传输层检查。媒体仍使用独立协议。

### 包与部署验证

| 验证对象 | 结果 | 证据 |
|---|---|---|
| 与清理前的七包对照 | ApiCompat 7/7。核对包、构建、测试和独立消费目录的 DLL 哈希。只有四个 Provider 包直接依赖 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1` | `package-api.json`、`package-dependencies.log`、`verified-inputs.txt` |
| 单独安装 DeepSeek、Qwen | 独立消费应用分别重编译，另取各自切换前已使用 MEAI 契约的应用二进制，保持哈希不变并加载新依赖。四次运行都只注册一组服务，禁止自动重定向，普通和流式各发送 1 次，得到 SDK 响应。未引入其他 Provider 包 | `consumer-eb27f6738d3f446ca92623074b5a8f1b/`、`consumer-74127a96d7fb4fabaddafd25dc04c11e/` |
| 并发路由与日志 | DeepSeek、Qwen 同一容器并发执行，200、400、SSE 各 1 次。56 条详细日志未见合成凭据、附加头、请求或响应内容 | `logging-27c6d75a611943bf8050fe8fee7b25f2/result.log` |

**旧 Provider 不能与清理后的 Core 混装。** 在独立目录逐家加载聊天类型，分别选用切换前的 OpenAI（P2）、Azure（P2.2）、DeepSeek（Azure Responses 完成后）和 Qwen（DeepSeek 完成后）程序集。原版 Core 与原版 Provider、新版 Core 与新版 Provider 均能加载。保留原 Provider 及 Abstractions、仅替换 Core 后，四家均因找不到内部基类而抛出 `TypeLoadException`。Azure 受影响的是原 `AzureChatCompletionsAdapter`。公开 API 对照不检查该内部继承关系。部署或回退须同时处理 Core、已安装的 Provider 及其依赖。见 `logging-27c6d75a611943bf8050fe8fee7b25f2/compat.log`。

### 最终回归

- AI Release 构建零警告、零错误，8 个测试项目 890/890，无跳过。DeepSeek 92/92，Qwen 97/97。两家的 C01～C08、S01～S06、T01～T06 全部通过，Azure 同时覆盖 R01～R05。Agent 模型边界 68/68，Core 并发与释放 9/9，出题 29/29。隔离 PostgreSQL 17 连续迁移两次，恢复测试 9/9，已关闭。见 `run-96c4610fba49484f9523b3f3e5e14e3b/`、`deepseek-counts.log` 和 `qwen-counts.log`。
- Azure Lab、AI Benchmarks 编译通过。Agent 示例 58/58、教育图像 290/290、架构 46/46。按项目、用例 ID、名称和结果比较清理前后的 TRX，890 项 AI 和 394 项示例与架构测试全部一致。删类前单跑的 9 项并发测试与删类后的用例 ID 一致。见 `samples/`、`before-after.log`。
- 从清理后的 NuGet 包注册 DeepSeek 和 Qwen，使用默认 HTTP 处理器并发访问本机 Kestrel 的两个独立路径。各执行普通、实时流、截断流和 307 四种请求。服务端把首个汉字拆到两次写入中，收到调用方确认已读到“你好”后才发送“世界”、尾部用量和 `[DONE]`。两家均在尾帧前交付首段，累计用量只报告一次。截断时保留首段并返回 `ResponseInvalid`。合计 8 次 HTTP 请求，无重放、无重定向后的第二次请求。服务已关闭。见 `loopback-799f0cd0a2df48729e33e50e60711938/result.log`。

**范围**　以上验证覆盖本地客户端和协议行为。未请求真实模型，未验证在线配额、计费、模型对 Schema 的支持或真实网络中的首段延迟。发布仍受 [P5](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#p5) 的固定 API 基线及全仓门禁约束。本轮未改发布基线，未执行发布。

<a id="p4"></a>

## P4　出题、Agent 和历史运行恢复

2026-12-24，生产基线 `71f7b67`，候选为包含本节的 P4 提交。Windows、.NET SDK 11.0.101、Release、net11.0、OpenAI 2.15.0、Microsoft.Extensions.AI.OpenAI 11.0.1。使用合成输入和离线 HTTP 处理器，本阶段的测试报告与日志保存在本机 `artifacts/meai-20261224/p4/`。只统计最终运行，专项复测不累加。

### 出错时能否切换格式

之前只要同一条错误包含格式名和“不支持”，Core 就可能把 HTTP 400 判为 `UnsupportedResponseFormat`。例如，供应商指出 Schema 的 `oneOf` 不受支持时，出题流程会切换格式并缓存，甚至把本次出题判为成功。基线测试预期 `DraftFailed`，实测为 `Accepted`。OpenAI C08 还复现了嵌套字段、无关参数被误判，共 3 个失败。见 `schema-red/` 和 `c08-red/`。

[AIProviderErrors](../../../MS.Microservice.AI/src/MS.Microservice.AI.Core/AIProviderErrors.cs) 现在优先读取错误码和参数名，只有明确拒绝输出格式才允许降级。当错误指向格式子字段或 Schema 关键字时，返回 `InvalidRequest`。可选的 `error.param` 只有在值为字符串时才作为参数名。首版修复在收到数组时丢失了错误码，见 `param-red/`。修正后，[C08](../../../MS.Microservice.AI/test/Shared/ChatProtocolTests.cs) 覆盖四个 Chat Completions 入口，核对错误分类、一次发送和响应释放。[Azure Responses](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs) 区分 `text.format` 和 `text.format.schema`。

### 出题的实际发送和逻辑调用

[QuestionGenerationRoutingTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.QuestionGeneration.Tests/QuestionGenerationRoutingTests.cs) 从依赖注入容器解析 Harness，经过默认路由、OpenAI Provider、MEAI 和 SDK，只替换末端 HTTP 处理器。出题、修复、审查分别配置 `draft`、`repair`、`review`，检查上下文标识只出现在用户消息中。每个成功响应给出 2 个输入和 1 个输出 Token，HTTP 错误不提供用量。将 Harness 的无效输出重试上限设为 0，便于单独观察格式降级和传输重试。

| 输入和预期 | HTTP 发送 | Harness 调用 | 实测 |
|---|---:|---:|---|
| 首次出题，模型依次拒绝 Schema、JSON Object | 5 | 3 | 纯文本返回空题干，先修复再审查，两个模型均从 Schema 开始，最终采纳，9 Token |
| 同一容器换一个 Harness 再次出题 | 2 | 2 | 出题直接用纯文本，审查仍用 Schema，采纳，6 Token |
| Schema 关键字错误，不应改变模型能力缓存 | 1 | 1 | `InvalidRequest`，停止于草稿。下一次仍用 Schema，出题和审查各发送 1 次 |
| 401、普通 400、首次 429。出题场景重试上限 0，Provider 上限 2 | 各 1 | 各 1 | 前两者为永久错误，429 为瞬时错误。均未重试或降级 |
| 两次明确拒绝格式后，纯文本响应截断、拒答、含未知字段、带代码围栏或含第二个 JSON 根 | 各 3 | 各 1 | 分别记录截断、拒答或结构错误，无成功候选 |

本轮保留两次模型解析，缓存键仍为供应商和模型。出题 39/39，含新增 10 项。原有领域测试继续验证阻断性问题不能被审查意见覆盖，修复不得越过字段白名单。见 `question-green2/`。

### Agent 预算与历史恢复

[ModelBoundaryTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs) 69/69。预算只剩一次时，格式不支持或瞬时错误都只发送一次。预算足够时，依次返回格式不支持、瞬时故障和求助提案，每步重开存储，观察到 Schema、JSON Object、JSON Object，一次决策、三步、三次发送、零工具调用。无效 Schema 只发送一次，停止于 `ModelFailed`。原有断言继续覆盖发送证据、费用上界、投影、撤权和非法提案。见 `model-green2/`。

使用本轮 Release 程序集重新编译恢复程序，分别读取[上轮留存的两代样本](../T-20261223-AGENT-HARNESS-FOLLOWUP/summary.md)（`d2171a3`、`e2a2c8d`）的副本。对照版本、预算、操作键、审批消费、事件和独立账本，8/8 通过。见 `snapshot-a7b4c73bf76643e2a8a9345b6ceae689/`，加载目录 DLL 与构建产物的哈希一致。

| 每代快照 | 结果 | 外部效果 |
|---|---|---|
| 暂停 v5 | 继续至成功 v10 | 沿用原请求，最终写入 1 笔 |
| 待审批 v4 | 批准后成功 v11 | 复核目标 1 次，写入 1 笔 |
| 已发出但未确认 v8 | 按原键查证后成功 v13 | 查询 1 次，未重发，账本内容未变 |
| 已完成 v8 | 仍为成功 v8 | 无新决策、查询或写入 |

逐条对照 50 条旧事件，顺序和原有字段值保持不变。继续推进的运行会把旧版本缺失的可空审计与计量字段写成 `null`，两个已完成文件逐字节不变。见 `history-check.log`。本轮未改内核、快照或恢复逻辑，未触发 22 条轨迹的复验条件。回退到旧程序仍需另行演练。

### 交付检查

- **AI 943/943，零跳过。** Release 构建零警告、零错误。OpenAI 135、Azure 214、DeepSeek 102、Qwen 107，四家覆盖 C01～C08、S01～S06、T01～T06，Azure 另有 R01～R05。Core 117，含 9 项并发与释放测试。出题 39、Agent 220、PostgreSQL 9。隔离 PostgreSQL 17 连续迁移两次，专用恢复脚本 9/9，数据库已关闭。见 `ai-build.log` 和 `run-e932067b2c7a475fbf4920aa2cb63ae7/`。
- **示例与架构 394/394，零跳过。** Agent 示例 58、教育图像 290、架构 46。教育图像测试覆盖默认场景、显式模型和图像请求。Azure Lab、AI Benchmarks 编译通过。见 `samples/`。
- **核对测试清单。** 按项目、用例 ID、名称和结果比对 P3 清理版。原有 890 项 AI 测试中 889 项一致，Azure Responses 的 1 个格式错误用例扩为 3 个。另增四家共 40 项 C08、10 项出题路由和 1 项 Agent 边界测试，净增 53 项。示例与架构测试清单一致。见 `acceptance-counts.log`。
- **七包对照 7/7。** 使用 SDK ApiCompat 对照 P3 清理版 `1.0.0-p3cleanup` 与本地验证包 `1.0.0-p4check`，核对包、构建和测试目录中的程序集哈希。见 `packages-8dcf7819904048cebeda028a25627ef5/`、`package-api.json` 和 `verified-inputs.txt`。两个版本号仅用于离线对照。

以上结果满足 [P4](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#p4) 的离线验收。未访问真实模型，未验证线上错误文案、计费或性能。未调整发布版本和固定 API 基线，未复跑 [P5](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#p5) 的全仓门禁。
