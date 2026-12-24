# MS.Microservice.AI 改造规划 · 优先使用官方 SDK

2026-12-24 修订 · P5 检查起点 `5d81245` · `net11.0` · P5 第 1～3 项已验收，尚未发布

**OpenAI、Azure、DeepSeek、Qwen 的 Chat Completions 和 Azure Responses 均已使用 OpenAI 官方 .NET SDK 与 Microsoft.Extensions.AI（MEAI），覆盖普通和流式请求。** 业务继续依赖 `IChatClient`。每个操作只有一条生产路径。[P2.1 至 P4 验收记录](../../docs/validation/T-20261224-MEAI-SDK/summary.md)列出 SDK 原生能力、需要补充的行为和仍未验证的范围。

本次修订取消代码行数、文件数及删除比例目标。即使接入后代码增加，只要业务约束全部满足、协议演进交给官方维护、变更影响范围清晰，就优先采用 SDK。各端点通过验收后直接替换旧路径。四个 Provider 现已共用 SDK 接入代码，旧的 Chat Completions 实现已删除。

[维护原则](#scope) · [调用边界](#boundary) · [阶段计划](#plan) · [协议矩阵](#protocol) · [验证与回退](#verification) · [资料](#sources)

<a id="scope"></a>

## 1. 如何选择实现

### 1.1 先让 SDK 负责协议

| 顺序 | 适用条件 | 实现选择 |
|---|---|---|
| 1 | 官方 SDK 的 MEAI 适配已覆盖目标能力 | 在现有 Provider 内调用适配出来的 `IChatClient`，直接使用标准消息、响应和更新 |
| 2 | MEAI 适配丢失了业务必需信息，原生 API 能提供 | 仅该操作改用官方 SDK 原生方法，在 Provider 内映射必要字段。无需另起一套通用消息模型 |
| 3 | 官方 SDK 有缺口，但提供公开扩展点 | 优先用选项、原始响应、传输策略或 HTTP 处理器补足。扩展只负责已验证的差异 |
| 4 | 上述路径均无法保障必要行为 | 只为受影响的供应商、API 和操作保留或实现专用协议。记录失败样本、业务后果、已尝试的官方能力和移除扩展的条件 |

这些选择发生在开发和验收阶段。生产每个操作只有一条实现，禁止运行时试错、双发、失败换客户端重试或新增兼容开关。官方能力尚未核实的路径列为待验证，不能直接判定为需要自研。

### 1.2 Clean Code 审查标准

- **职责清晰。** 路由负责模型选择，Provider 负责调用 SDK，治理层负责额度与观测，业务层解释结果。认证、重试、限额、异常翻译各有明确的执行位置。
- **沿用已有边界。** 直接修改现有 Provider 和注册。不要预建通用 SDK 工厂、第二套客户端接口、协议插件系统或新的共享包。两个真实调用点有相同变化原因时，再考虑提取复用。
- **只扩展缺失能力。** 例如响应字节限额放在读取边界。如果只缺一个错误字段，先检查 SDK 暴露的原始数据。不要为统一更新形状重写 SSE，也不要默认对每个响应完整反序列化两次。
- **用变更验证可维护性。** SDK 升级应能通过更新包和运行契约测试完成。供应商字段变化应局限于其 Provider 和对应测试。若必须同步修改业务、Core 和多个无关供应商，评审时说明跨层原因并重新检查边界。
- **删除被替代的实现。** 同一次变更移除该操作的旧注册、自研序列化和解析分支。仍被其他操作使用的代码按真实引用保留。每个自研扩展用一个可复现的故障或边界用例证明必要性，升级 SDK 时复查。

<a id="boundary"></a>

## 2. 调用边界与契约

### 2.1 谁负责一次调用

下图展示目标调用路径。普通调用与 Agent 共用供应商实现。Agent 直接传入已解析模型，避免再次选择路由或引入隐式重试。

```mermaid
flowchart TB
    A["普通调用方与出题客户端"] -->|IChatClient| B["RoutingAIChatClient"]
    B -->|校验、解析模型并按配置治理| P["选定的 IAIChatProvider"]
    H["AgentRuntime"] -->|预留预算| G["ChatModelGateway"]
    G -->|固定模型，重试上限为零| P
    P -->|已确定的供应商和操作| S["官方 SDK 或其 MEAI 适配"]
    S -->|必要时补充传输约束| T["受控 HTTP 传输"]
```

图中展示首选路径。已证明 SDK 无法覆盖的操作由对应 Provider 单独处理，仍须遵守下表约束。

| 层次 | 责任 | 禁止出现的重复行为 |
|---|---|---|
| 宿主与 [模型解析器](../src/MS.Microservice.AI.Core/DefaultAIModelResolver.cs) | 确认场景、Provider、模型别名、实际部署、超时和重试上限 | 重试时切换部署，或由模型内容指定路由 |
| [AIProductionPipeline](../src/MS.Microservice.AI.Core/AIProductionPipeline.cs) | 普通请求按 Provider 和模型应用熔断、限流和成本报告，流式报告在枚举结束或释放时完成 | 重复执行治理，或让报告器故障改变原始结果 |
| [AIProviderConcurrency](../src/MS.Microservice.AI.Core/AIProviderConcurrency.cs) | 同一容器内，同名 Provider 的 Chat 和媒体共享名额，覆盖所有重试及流式枚举 | 外层和 Provider 重复领取同一信号量，导致并发上限为 1 时自锁 |
| [AIHttpExecution](../src/MS.Microservice.AI.Core/AIHttpExecution.cs) 或等价执行层 | 普通请求保留项目重试分类和次数，逐次新建请求。流式只允许在交付前按原握手规则重试 | SDK、HTTP Handler、MEAI 故障转移与外层叠加重试 |
| [AgentBudget](../src/MS.Microservice.AI.AgentHarness/AgentBudget.cs) 与 [AgentRuntime](../src/MS.Microservice.AI.AgentHarness/AgentRuntime.cs) | 一次网关调用最多发送一次。新尝试由内核批准并重新预留 | 在 SDK 或网关内降级格式、重试、换模型或执行工具 |

普通调用的成本报告是观测数据。Agent 的费用预留、结算和运行状态由内核保存。两条路径分别计数，不能用遥测结果反推请求是否已经发出。

### 2.2 已生效的标准类型映射

| 迁移前 | 当前契约 | 调用方需要处理的变化 |
|---|---|---|
| `IAIChatClient` | `IChatClient.GetResponseAsync`、`GetStreamingResponseAsync` | 通过 DI 获取客户端，传递取消令牌，及时释放枚举器 |
| `AIChatMessage` | `ChatMessage`、`ChatRole` | 每条消息只支持一个纯文本片段，保留角色和消息顺序。发送前拒绝工具、非文本内容及不能无损表达的选项 |
| `AIChatRequest` | 消息列表与 `ChatOptions`，按需使用 [AIChatOptions](../src/MS.Microservice.AI.Abstractions/AIChatOptions.cs) | 标准选项承载 `ModelId`、`MaxOutputTokens`、`Temperature` 和 `TopP`。扩展字段为 `Provider`、`Scenario`、`RequestId`、`Timeout`、`Strict`，只接受受信任的宿主输入 |
| `AIChatResponseFormat`、`AIChatResponseFormatKind` | `ChatResponseFormat.Text`、`Json`、`ForJsonSchema` | Schema 必须具名且为对象。`Strict` 默认开启，核对实际发出的两种布尔值 |
| `AIChatResponse` | `ChatResponse`、`ChatFinishReason`、`UsageDetails` | 正文 ID 写入 `ResponseId`，供应商及其请求号通过 [AIChatMetadata](../src/MS.Microservice.AI.Abstractions/AIChatMetadata.cs) 读取。缺失用量保留 `null`，旧普通响应返回零值 |
| `AIChatStreamChunk` | `ChatResponseUpdate`、`UsageContent` | P2 将结束原因和用量合并。迁移后读完整个枚举，允许用量独立到达。只有正常结束且具备有效完成依据才能确认成功 |

以上七个旧类型均已删除。`AIUsage` 仍用于媒体和成本报告。标准用量转入计费模型时检查数值范围。普通成本报告的零值不能据以认定 Agent 未发送或可退款。

采样参数由调用方传入时为单精度。`1.99999999` 会舍入为 `2` 并被拒绝。需要该精度时使用场景配置，在 C02 检查发出的 JSON 数值。指定 `Provider` 时必须同时指定 `ModelId`。

### 2.3 注册与依赖

- [AIServiceCollectionExtensions](../src/MS.Microservice.AI.Core/AIServiceCollectionExtensions.cs) 用 `TryAddSingleton` 注册 [RoutingAIChatClient](../src/MS.Microservice.AI.Core/RoutingAIChatClient.cs)，尊重宿主在先注册。路由复制并校验输入，容器管理共享服务。自定义客户端须自行满足适用的治理要求。
- [IAIChatProvider](../src/MS.Microservice.AI.Abstractions/IAIChatProvider.cs) 接收已解析模型、标准消息、`AIChatOptions` 和取消令牌。自定义 Provider 及模型解析器须更新签名。禁止恢复旧入口、双注册、运行时切换或失败后换实现重发。
- [中央依赖](../../Directory.Packages.props) 统一版本。供应商 SDK 只由使用它的供应商项目直接引用。Core、公共抽象、出题及 Agent 内核不得引用供应商具体类型。若选用 MEAI 适配，内部客户端从已解析目标构造，禁止从 DI 再解析外层 `IChatClient` 造成递归。
- 复用宿主管理的传输和 SDK 支持复用的客户端。按可信配置隔离端点、凭据与部署，不按用户输入建立无界缓存。每次请求独立创建可变选项。按创建者的所有权释放响应、枚举器和客户端。

<a id="plan"></a>

## 3. 分阶段实施计划

| 阶段 | 当前状态 | 交付条件 |
|---|---|---|
| [P0](#p0)～[P2](#p2) | 已完成 | 保留历史测试和发布差异，作为复查依据 |
| [P2.1](#p21) | 已完成 | 区分官方协议、项目保证与旧实现细节，先验证测试本身 |
| [P2.2](#p22) | 已完成 | OpenAI 普通和流式通过 SDK、MEAI 和业务回归。阶段验收不代表具备发布条件 |
| [P3](#p3) | 已完成 | Azure 两种聊天协议、DeepSeek 和 Qwen 已分批通过离线验收 |
| [P4](#p4) | 已完成 | 已移除旧聊天协议实现，修正格式降级误判，验收出题、Agent、示例和历史快照恢复 |
| [P5](#p5) | 部分完成 | 已完成七包版本、API 门禁和独立消费验证。全仓回归部分完成，暂缓回退演练 |

每次只改一个可独立验证的操作。通过该操作的协议、治理和 P4 回归后再交付。发布准备可提前进行。P2.1 的断言变更与生产替换分别审查，避免实现和验收同时改变而掩盖回归。

<a id="p0"></a>

### P0　冻结行为和调用方（`4a3cfdb`）

[ChatProtocolTests](../test/Shared/ChatProtocolTests.cs)、[AzureResponsesChatTests](../test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs) 和 [ModelBoundaryTests](../test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs) 等覆盖请求、终态、错误、预算及资源释放。AI 527/527，七包 API、旧源码重编译及原程序加载均通过。人为删除 `strict`、多发请求、重复首块或删除唯一完成信号，触发全部 5 个预期失败。旧调用程序仅从 P0 提交的 `test/Compatibility/` 取用。

<a id="p1"></a>

### P1　直接切换公共契约（`e925102`）

按[类型映射](#boundary)替换接口及调用方。[请求校验](../src/MS.Microservice.AI.Core/AIRequestValidator.cs)、[模型解析](../src/MS.Microservice.AI.Core/DefaultAIModelResolver.cs)、[Provider 工厂](../src/MS.Microservice.AI.Core/DefaultAIProviderFactory.cs) 和治理管线保留各自职责。AI 533/533。旧源码和旧二进制不兼容，发布影响见 [P5](#p5)。

<a id="p2"></a>

### P2　如何解读上一次 SDK 试验（`699a83d`）

[历史验收记录](../../docs/validation/T-20261224-MEAI/summary.md)中的候选使用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`。普通请求经字段修正和预检后通过 27/27，流式通过 0/13。这个数字衡量候选对当时测试的符合程度。选定的自研实现通过 AI 全量 546/546。两组结果均来自离线环境。

原生 `CompleteChatStreamingAsync` 的离线复核确认，正常样本依次返回文本、结束原因和用量。原 [AssertCompleted](../test/Shared/ChatProtocolTests.cs) 要求恰好两条更新，因而拒绝了可用结果。另有异常子类型和测试等待点造成的失败。真正值得保留的风险是，仅 `[DONE]` 与空流都产生零条更新，文本后直接断开与文本后仅有 `[DONE]` 都可能只产生文本。仅看枚举结束无法区分这些输入。

<a id="p21"></a>

### P2.1　重建验收依据

**只改测试与契约说明。** 保留 P2 的原始结果。先让现有实现和官方 SDK 分别运行同一套合成响应，明确预期差异，再修改生产代码。

| 文件 | 具体改造 | 验收 |
|---|---|---|
| [ChatProtocolTests.cs](../test/Shared/ChatProtocolTests.cs) | 将 `AssertRequest` 的整包相等拆为必要字段和端点特有字段。将 `AssertCompleted` 改为按消费顺序收集文本、结束原因、用量和异常 | 两条与三条更新都通过。缺文字、重复正文、错误计费、丢失 `strict=false` 或输出上限时必须失败 |
| [SdkChatParityTests.cs](../test/MS.Microservice.AI.OpenAI.Tests/SdkChatParityTests.cs) | 对相同字节分别调用原生 `CompleteChatStreamingAsync` 和 `AsIChatClient().GetStreamingResponseAsync`。保留能定位差异的最小样本 | 分别记录文本、完成依据和用量。SDK 修复已知差异后重新评估对应扩展，不把旧缺陷写成产品要求 |
| [OpenAIChatProviderTests.cs](../test/MS.Microservice.AI.OpenAI.Tests/OpenAIChatProviderTests.cs)、[AIConcurrencyLeaseTests.cs](../test/MS.Microservice.AI.Core.Tests/AIConcurrencyLeaseTests.cs) | 用可控的分段传输阻塞后半段，观察首段交付后取消、超时和提前退出。按公开错误契约断言 | 流未结束前能读到首段，停止后名额可复用。区分测试装置未就绪与被测操作超时。解析异常允许合法子类，公开错误码仍须一致 |
| [模块 README](../README.md#chat-api-migration)、[设计说明](design.md) | 逐项列出调用方可见的变化和受影响的端点。核查外部调用方是否依赖单一终块、仅 DONE 成功或精确采样值 | 已承诺的行为不得靠改测试取消。需要改变公开语义时先明确迁移策略并取得确认，未决项保留原要求 |

**退出条件。** [25 个场景](#protocol)各有适用端点、测试入口和预期。重新归类原 13 项失败，分别标注实际产品差异、旧实现细节和测试装置问题。通过反向测试确认检查能发现截断被当作成功、文本错序或重复、缺失用量被填零和重复发送。

<a id="p22"></a>

### P2.2　OpenAI 官方 SDK 先行

本阶段只替换 OpenAI Chat Completions。普通调用使用 `AsIChatClient().GetResponseAsync`，流式调用使用 `AsIChatClient().GetStreamingResponseAsync`。锁定版本的适配器分别调用 `ChatClient.CompleteChatAsync` 和 `ChatClient.CompleteChatStreamingAsync`。两条路径都用生产入口返回的 SDK 类型和实际 HTTP 请求验证。未改用 Agent Framework，未改造媒体、Azure Responses 或其余供应商的协议。

| 位置 | 已实施的变化 | 需要继续验证的行为 |
|---|---|---|
| [项目文件](../src/MS.Microservice.AI.OpenAI/MS.Microservice.AI.OpenAI.csproj)、[注册](../src/MS.Microservice.AI.OpenAI/OpenAIBuilderExtensions.cs) | OpenAI 项目直接引用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`。复用命名客户端的连接池，按模型计时，禁用默认重定向、SDK 重试与额外网络时限 | C01、T01、T04、T06。核对路径前缀、凭据、媒体注册、跨能力并发、Agent 零重试 |
| [OpenAIChatProvider](../src/MS.Microservice.AI.OpenAI/OpenAIChatProvider.cs) 和[共享调用代码](../src/Shared/OpenAIChat/OpenAIChatCompletions.cs) | SDK 负责消息和请求序列化，MEAI 映射文本、更新及用量。纯文本省略格式，具名 Schema 通过 SDK 原生选项保持原约束。采样值若不能无损转换为 float，用 SDK 的实验性 `Patch` 写入 double | C02～C06。指定输出上限时只发送 `max_completion_tokens`，自定义端点需接受这个字段。验证可选字段、strict 两种取值、未知角色、精度和普通响应缺失结束原因 |
| [共享执行层](../src/MS.Microservice.AI.Core/ChatCompletionsProviderBase.cs)、[OpenAIChatTransport](../src/Shared/OpenAIChat/OpenAIChatTransport.cs) | 复用 `AIHttpExecution`、`AIResponseReader` 和 `AIProviderErrors`。传输层只预检查 SDK 可能丢失或误判的响应证据，保留请求号、状态和原始失败 | C06～C08、T01～T06。检查 200 错误、拒答、Token 溢出、错误分类、成功及失败正文预算、取消与释放 |
| [OpenAIChatStream](../src/Shared/OpenAIChat/OpenAIChatStream.cs)、[流式回归](../test/Shared/ChatProtocolTests.cs) | 在 SDK 读取前应用单行预算并识别明确完成信号。逐帧转交，保留首段响应。仅在读完尾部后交付一次结束原因及累计用量 | S01～S06。检查分片、超大行、空流、截断、仅 DONE、无末尾空行、冲突和重复计数、拒答及退出。不能重放已交付文本 |
| [业务回归](../test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)、[SDK 对照](../test/MS.Microservice.AI.OpenAI.Tests/SdkChatParityTests.cs) | 通过真实 Provider 检查原生响应、拒答提案、用量溢出、格式降级及发送次数。出题和 Agent 的领域判断继续留在各自模块 | P4。提案同时带有拒答时，Agent 记录一次发送并停止，工具调用为零 |

**维护条件。** 升级时先对照原生 SDK、MEAI 和生产入口。如果 SDK 能保留原始错误、拒答、完成信号及计数证据，且原来的失败样本在移除对应扩展后仍通过，就删除该扩展。若不满足这些条件，保持当前单一路径。不得在失败回调里换客户端重发。

<a id="p3"></a>

### P3　按端点接入，按操作验收

**Azure Chat Completions、Azure Responses、DeepSeek 和 Qwen 已完成。** [Azure 项目](../src/MS.Microservice.AI.Azure/MS.Microservice.AI.Azure.csproj) 与 OpenAI 项目分别引用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`，编译同一份[内部调用代码](../src/Shared/OpenAIChat/OpenAIChatCompletions.cs)。只安装 Azure 包也能使用普通和流式接口。Core、公共抽象和 Agent 内核均不引用供应商 SDK。

Azure 调用在分派时确定资源、部署、认证和输出上限字段。已删除旧 Chat Completions 适配器及其注册。Azure Responses 复用 [SDK 传输](../src/Shared/OpenAIChat/OpenAITransport.cs)和[聊天选项](../src/Shared/OpenAIChat/OpenAIChatOptions.cs)，旧 HTTP 适配器及其注册均已移除。

[DeepSeek 项目](../src/MS.Microservice.AI.DeepSeek/MS.Microservice.AI.DeepSeek.csproj)、[Qwen 项目](../src/MS.Microservice.AI.Qwen/MS.Microservice.AI.Qwen.csproj)与 OpenAI 共用 [Bearer 认证的聊天入口](../src/Shared/BearerChatProvider.cs)，分别打包。调用两家的 OpenAI 兼容端点时使用 OpenAI 官方 SDK 和 MEAI 适配包。各端点的地址、上限字段和供应商特有错误以对应的请求、响应测试为准。模型对 JSON Schema 的支持需单独核实。

| 路径与涉及文件 | 首选方案 | 供应商特有验收 |
|---|---|---|
| Azure Chat Completions · [Provider](../src/MS.Microservice.AI.Azure/AzureChatProvider.cs)、[部署路由](../src/MS.Microservice.AI.Azure/AzureDeploymentRouter.cs)、[注册](../src/MS.Microservice.AI.Azure/AzureBuilderExtensions.cs) | 通过 `ChatClient.AsIChatClient()` 调用 Azure v1。资源密钥使用 SDK 认证策略，按部署选择 Token 字段。升级时核对[实验性扩展及失败样本](azure-configuration.md) | [协议测试](../test/MS.Microservice.AI.Azure.Tests/AzureChatProtocolTests.cs)、[部署测试](../test/MS.Microservice.AI.Azure.Tests/AzureChatRoutingTests.cs) 和[云配置测试](../test/MS.Microservice.AI.Azure.Tests/AzureCloudChatRoutingTests.cs)。覆盖禁用资源、首个可用部署、显式别名、无映射和固定重试。配置 `AzureCloud.CHAT` 后不回退至候选列表 |
| Azure Responses · [AzureResponses](../src/MS.Microservice.AI.Azure/AzureResponses.cs)、[AzureResponsesTransport](../src/MS.Microservice.AI.Azure/AzureResponsesTransport.cs)、`AzureChatProvider.cs` | `ResponsesClient.AsIChatClient(部署名)` 处理普通与流式请求。显式关闭存储，从原生事件判定完成、拒答与用量。客户端和 MEAI 入口标有 `OPENAI001` | [R01～R05](#responses)、[Responses 协议测试](../test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs)、[传输测试](../test/MS.Microservice.AI.Azure.Tests/AzureResponsesTransportTests.cs)及[共享 T 组](../test/Shared/ChatTransportTests.cs)。检查完整历史、`store: false`、多行事件、拒答、终态、用量及无重播 |
| DeepSeek · [DeepSeekChatProvider.cs](../src/MS.Microservice.AI.DeepSeek/DeepSeekChatProvider.cs)、`DeepSeekBuilderExtensions.cs`、`DeepSeekOptionsValidator.cs` | 普通和流式调用使用 `ChatClient.AsIChatClient()`，发送 Bearer 和 `max_tokens`。在 SDK 解析前识别两种生成中断 | [DeepSeekChatProviderTests](../test/MS.Microservice.AI.DeepSeek.Tests/DeepSeekChatProviderTests.cs) 和 `DeepSeekCapabilitySupportTests`。默认请求为 `https://api.deepseek.com/chat/completions`，自定义地址保留路径前缀。只以 `content` 作为答案。只有 `[DONE]` 的流也能完成。`aborted` 与 `insufficient_system_resource` 使调用失败。TTS 请求零发送 |
| Qwen · [QwenChatProvider.cs](../src/MS.Microservice.AI.Qwen/QwenChatProvider.cs)、`QwenBuilderExtensions.cs`、`QwenProviderDefaults.cs` | 普通和流式均使用 `ChatClient.AsIChatClient()`。发送 Bearer、`max_tokens` 和自定义请求头，保留 `x-dashscope-request-id`。聊天和媒体共用并发名额，参考图接口继续走原协议 | [QwenChatProviderTests](../test/MS.Microservice.AI.Qwen.Tests/QwenChatProviderTests.cs) 和 `QwenMediaProviderTests`。请求路径保留 `/compatible-mode/v1/chat/completions`，尾部用量计入一次，参考图和普通编辑的端点、正文及限额不变 |

每条 Chat Completions 路径复跑 C、S、T 组。Responses 使用 R、T 组。未支持的能力要验证调用前拒绝，不能以其他端点通过代替。每个自研例外在对应供应商文档记录最小失败输入、官方接口限制、扩展所在方法和复验用例，无需新建运行时能力注册表。

<a id="p4"></a>

### P4　验证业务调用与恢复，清理旧实现

**[P4 离线验收通过](../../docs/validation/T-20261224-MEAI-SDK/summary.md#p4)。** 出题和 Agent 共用 [AIProviderErrors](../src/MS.Microservice.AI.Core/AIProviderErrors.cs) 判断是否允许切换输出格式。对聊天请求的 HTTP 400，优先识别明确的错误码和参数名。只有文字描述时，必须能判断供应商拒绝的是格式本身。例如，供应商不支持当前 Schema 里的 `oneOf` 时，应返回 `InvalidRequest`。误判会让出题客户端缓存错误的模型能力，还会让 Agent 额外申请一次发送。

[Core 并发测试](../test/MS.Microservice.AI.Core.Tests/AIConcurrencyLeaseTests.cs)通过 `AddOpenAI()` 获取聊天和 TTS 服务，只在 HTTP 处理器中模拟响应。9 项测试覆盖取得并发名额后、发送前发生异常，响应释放失败，提前结束流和取消等待。删除 `OpenAICompatibleChatProviderBase` 及其请求组装、JSON 类型和 SSE 解析代码后，四个 Provider 都只经 SDK 发送聊天请求。

[ChatCompletionsProviderBase](../src/MS.Microservice.AI.Core/ChatCompletionsProviderBase.cs) 仍负责并发、超时、释放及重试。[OpenAIChatStream](../src/Shared/OpenAIChat/OpenAIChatStream.cs) 在 SDK 读取前检查流式行预算和结束证据。媒体服务继续使用自己的请求构建逻辑。

#### 出题

**涉及文件。** [AIChatQuestionModelClient.cs](../src/MS.Microservice.AI.QuestionGeneration/AIChat/AIChatQuestionModelClient.cs)、[SystemTextJsonQuestionContract.cs](../src/MS.Microservice.AI.QuestionGeneration/Serialization/SystemTextJsonQuestionContract.cs)、[QuestionGenerationServiceCollectionExtensions.cs](../src/MS.Microservice.AI.QuestionGeneration/DependencyInjection/QuestionGenerationServiceCollectionExtensions.cs)。[QuestionGenerationHarness.cs](../src/MS.Microservice.AI.QuestionGeneration/Pipeline/QuestionGenerationHarness.cs) 作为行为基准。

`DraftAsync`、`ReviewAsync`、`RepairAsync` 分别传入场景，系统指令与业务资料分开发送。`CompleteAsync` 先解析场景获取格式能力缓存键，再把含场景的选项交给 `IChatClient`。默认路由会再次解析。P1 没有合并这两次解析，也没有引入通用反序列化替代领域契约。

若后续调整解析过程，在场景重试上限为 0、Provider 上限为 2 时注入首次 429，分别记录基线与候选的模型、缓存键、实际发送次数和生效重试上限。只有明确的 `UnsupportedResponseFormat` 才能按 Schema、JSON Object、Text 依次降级。若改变生效配置，单独评审行为差异。

**验收。** 复跑 [模型客户端测试](../test/MS.Microservice.AI.QuestionGeneration.Tests/AIChatQuestionModelClientTests.cs)、[JSON 契约测试](../test/MS.Microservice.AI.QuestionGeneration.Tests/SystemTextJsonQuestionContractTests.cs)、`QuestionGenerationHarnessTests.cs` 和 `QuestionGenerationDependencyInjectionTests.cs`。连续两次调用同一模型时，第二次跳过已确认不支持的格式，另一模型不受影响。认证失败不降级。截断、拒答、未知字段、代码围栏和多余根内容不能成为成功候选。格式降级的 HTTP 次数与 Harness 的逻辑尝试数分开记录。审查结论不能覆盖阻断性问题，修复不得越过白名单。

[出题路由测试](../test/MS.Microservice.AI.QuestionGeneration.Tests/QuestionGenerationRoutingTests.cs)使用生产环境的服务注册方式，通过 MEAI 和 OpenAI SDK 发出请求，只替换末端 HTTP 处理器。首次出题在两次降级后得到题干为空的候选，再经修复和审查，合计发送 5 次，Harness 记录 3 次调用。第二次出题复用同一模型的纯文本格式，审查模型仍用 Schema，合计发送 2 次、记录 2 次。场景重试上限为 0、Provider 上限为 2 时，首次 429 只发送 1 次。

#### AgentHarness

**涉及文件。** [ChatModelGateway.cs](../src/MS.Microservice.AI.AgentHarness.Adapters/ChatModelGateway.cs)、[ModelProposal.cs](../src/MS.Microservice.AI.AgentHarness.Adapters/ModelProposal.cs)、[RuntimeContracts.cs](../src/MS.Microservice.AI.AgentHarness.Abstractions/RuntimeContracts.cs)、[DemoModel.cs](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/DemoModel.cs)。不将 MEAI 类型写入内核契约或快照。

沿用 `ChatModelGateway`。它将已解析模型的 `MaxRetryAttempts` 设为零，直接调用 `IAIChatProvider`。格式变更和再次发送由内核逐次批准。修改网关、传输或处理器时，复跑 [ModelBoundaryTests](../test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)，检查 `IModelGateway.Route`、费用上界、输入边界、六字段提案和引用步号。

| 输入或故障 | 必须观察到 |
|---|---|
| 请求预算只剩 1 次，首次返回格式不支持或瞬时错误 | 传输只记录 1 次发送，工具调用 0 次，不能在客户端内重试 |
| 依次返回格式不支持、瞬时错误、有效求助提案，每步重开存储 | 1 次逻辑决策，3 次单步，3 次发送，格式依次为 Schema、JSON、JSON |
| 请求的 Schema 无效，错误描述中含有“不支持” | 只发送 1 次，以 `ModelFailed` 停止，不再申请降级，工具调用 0 次 |
| 本地拒绝、发送后断连、已收到状态但 JSON 损坏 | 分别为确定未发、发送未知、确认已发。只有确定未发才可按现有规则释放本次预留 |
| 无用量、矛盾用量、费用超过上界 | 无依据不得退费。超上界保留发送记录和可确认的实际金额，以 `ModelUsageInvalid` 停止 |
| 历史证据撤权、投影失败、伪造控制字段 | 撤权或投影失败时不发送原文。非法提案不触发工具，纠错请求仍只包含允许字段 |

修改内核、快照或恢复逻辑时，复核 [既有验收记录](../../docs/validation/T-20261223-AGENT-HARNESS-FOLLOWUP/summary.md) 中的 22 条轨迹。比较停止原因、事件顺序、费用、发送次数、批准消费、操作键和独立账本。历史记录只用作对照，不能代替候选版本的验收。

#### 示例和宿主

P1 已迁移受影响的调用点。P4 复验[教育图像](../../samples/AI/MS.Microservice.Samples.EducationalImages/)测试 290/290、Agent 示例 58/58、架构 46/46。[Azure Lab](../../samples/Lab/MS.Microservice.Lab.Azure/) 和 [AI Benchmarks](../../benchmarks/MS.Microservice.AI.Benchmarks/) 均已编译，未验证云端行为或性能收益。变更注册和模型选择时，复验 `EducationalImageServices.cs`、`PlanGeneratorClient.cs`、`AzureLabScenario.cs` 以及 Azure Lab 和 AI Benchmarks 的 `Program.cs`，覆盖显式模型、默认场景及媒体调用。

<a id="p5"></a>

### P5　发布前验证破坏性升级与回退

**按破坏性升级处理，暂不发布。** 七个包的首个 MEAI 主版本定为 `1.0.0`。已完成[版本和 API 验收](../../docs/validation/T-20261224-MEAI-P5-API/summary.md)，[独立消费验证](../../docs/validation/T-20261224-MEAI-P5-CONSUMER/summary.md)也已通过。第 4 项全仓回归仍有未通过的门禁。

P2、P2.2、P3 各批次及 P4 的七包 API 对照均已通过。P4 对照的是 P3 清理版。已切换到 MEAI 契约的应用可参考[分阶段验收记录](../../docs/validation/T-20261224-MEAI-SDK/summary.md)。Azure、DeepSeek、Qwen 的独立消费程序在切换各自协议前编译，保留应用二进制、完整更新依赖后通过注册和普通、流式请求。P1 之前使用自研聊天契约的应用仍须修改源码并重新编译。P0 二进制加载 P2 时抛出 `TypeLoadException`。

**部署和回退须成组进行。** 迁移前的 OpenAI、Azure、DeepSeek 和 Qwen 包都引用了 Core 的内部聊天基类。保留这些 Provider 而仅替换 Core 时，四家的聊天类型加载都抛出 `TypeLoadException`。公开 API 对照无法覆盖这项内部依赖。更新 Core 时同步更新宿主已安装的 Provider，并还原完整的 SDK 和 MEAI 依赖。

| 顺序与涉及文件 | 验收结果和剩余工作 |
|---|---|
| 1. 版本与调用方 · [迁移指南](../README.md#chat-api-migration)、[版本策略](../../docs/decisions/0005-ai-chat-package-contracts.md)、[发布清单](../../build/module-tools.ps1) | 已完成。七包共用 `AIChatVersionPrefix`。GitHub 配置与预发布标签分别在本地打包，核对依赖范围和升级顺序。已保留旧源码编译失败和旧二进制加载失败的证据。宿主必须同步更新 Core 和已安装的 Provider |
| 2. API 门禁 · [审查规则](../../docs/components/api-compatibility.md)、[固定基线](../../build/api-baseline.json)、[检查脚本](../../build/validate-api-compatibility.ps1) | 已完成。默认门禁 22/22，含全部七个 AI 包。保留 `3a48c1b`，单独审查后仅 Abstractions、Core、QuestionGeneration 对照 P1 的 `e925102`。使用 `-OriginalBaseline` 仍会失败并复现[18 条历史差异](../../docs/validation/T-20261224-MEAI-P5-API/summary.md#historical)。禁止为消除失败直接刷新基线或关闭诊断 |
| 3. 消费验证 · [检查脚本](../../build/validate-ai-consumption.ps1)、[独立宿主](../../build/consumers/AIConsumer.cs) | 已完成。两套本地七包在独立目录还原。DI、手动构造、自定义 Provider 和解析器、出题构造、四家普通和流式请求通过。核对了 SDK 依赖、公开签名和旧入口。使用 `1.0.0` 包内 DLL 的相关测试 714/714。P0 旧源码和二进制仍不兼容 |
| 4. 全仓验证 · [CI](../../.github/workflows/dotnet-ci.yml)、[数据库恢复脚本](../../build/test-agent-harness-postgres.ps1) | 部分完成。[全仓回归记录](../../docs/validation/T-20261224-MEAI-P5-REGRESSION/summary.md)逐项对照原 13 项失败和 160 项跳过。独立副本 4,713 通过、0 失败、160 跳过，原 13 项全部通过。PostgreSQL 16、17 恢复各 9/9。修复视频快照和分析器高危依赖后，原跳过项累计 146 项通过、14 项受阻。容器、消息恢复与 Redis 实库仍待验证，暂缓回退演练 |
| 5. 回退演练 · [运行与升级指南](../../docs/agent-harness-v1/getting-started.md)、宿主发布产物 | 待做。保存上一组已验证的应用、配置与依赖，用同一批故障样本验证整组回退。核对待审批、写入未确认、暂停和已完成的运行。确保预算、操作键与已发请求记录不丢失，未决操作不重复执行 |

满足以上条件后再作发布决定。无需为发布再加兼容层、切换开关或备用传输。

### 后续批次　语音与图像

Chat 迁移期间只做媒体回归。下一批按 TTS、ASR、图像生成与编辑逐项优先采用供应商官方 SDK。先保留现有媒体公共契约，是否采用 MEAI 媒体接口单独评审。每项沿用第 1 节的选型规则和 T 组适用约束。

| 范围与文件 | 候选与验收依据 |
|---|---|
| `Abstractions/AITts*.cs`、`Core/OpenAICompatibleTtsProviderBase.cs`、`Azure/AzureSpeechTtsAdapter.cs` | `ITextToSpeechClient`。核对音色、速度、音频格式、MIME 回退、SSML、区域地址和密钥头。保留 Azure Speech 专用协议 |
| `Abstractions/AIAsr*.cs`、`Core/OpenAICompatibleAsrProviderBase.cs`、`Azure/AzureAsrProvider.cs` | `ISpeechToTextClient`。核对 multipart 文件名、语言、提示词、`verbose_json`、时间戳和 Azure 的 JSON 格式限制 |
| `Abstractions/AIImage*.cs`、`Core/OpenAICompatibleImage*ProviderBase.cs`、`Azure/AzureImageProvider.cs`、`Qwen/QwenImageEditProvider.cs` | `IImageGenerator` 用 `OriginalImages` 区分生成和编辑。逐项比对 Mask、Quality、尺寸、数量、URL 和二进制输出、Azure 部署路径与图片字段名。保留 Qwen 专用参考图请求及错误映射 |

媒体验收复用 `OpenAIMediaProviderTests`、`QwenMediaProviderTests`、`AzureAudioRoutingTests`、`AzureSpeechTtsTests`、`AzureImageRoutingTests`、`AzureCloudImageRoutingTests`。确认 `AIBinaryContent`、`AIUsage` 及共享媒体基类的全部消费者迁移后，再讨论旧类型退出。

<a id="protocol"></a>

## 4. 标准协议验收矩阵

以下是目标验收规则。以供应商文档、公开契约和实际调用方需求为依据。历史样本用于发现差异。每次只运行一个版本，使用相同合成输入、时钟、脱敏头和受控传输。保留角色、消息顺序和必要字段，不比较无业务含义的默认字段或诊断头。对不符合标准但已承诺处理的输入，保留对应端点的回归测试。

<a id="chat"></a>

### 4.1 Chat Completions 与结构化输出

以 [四个 Provider 共用的 SDK 请求选项](../src/Shared/OpenAIChat/OpenAIChatCompletions.cs)、[错误翻译](../src/MS.Microservice.AI.Core/AIProviderErrors.cs) 和 [请求校验](../src/MS.Microservice.AI.Core/AIRequestValidator.cs) 为排查入口。

| 编号 | 输入或故障 | 必须断言 |
|---|---|---|
| C01 | 默认端点、自定义基地址、显式模型、场景模型 | POST 到选定端点的 `chat/completions`，路径前缀保留。OpenAI 兼容路径使用 Bearer，Azure 使用所选资源 `api-key`。不串用其他部署凭据 |
| C02 | 普通文本、JSON Object，分别设置和省略采样参数 | 角色、消息顺序及正文一致。文本允许端点支持的默认值或显式文本格式，普通请求允许省略等价的 `stream=false`。JSON Object 发 `{"type":"json_object"}`。核对 `temperature`、`top_p`、`stream` 及未配置字段 |
| C03 | 具名对象 Schema，分别指定 `strict=true` 和 `false` | `response_format.type=json_schema`，嵌套 `json_schema.name/schema/strict` 与输入一致。保留 required、枚举、可空字段和 `additionalProperties`，检测 SDK 自动重写 |
| C04 | 缺少 Schema 名、非对象 Schema、空消息、非法数值、结构化流式 | 路由校验抛 `AIConfigurationException`，请求计数为 0。只传 Provider 而缺少 ModelId 也必须拒绝 |
| C05 | 设置输出上限为 128 | 根据目标端点、模型以及 Azure 部署配置，在 `max_tokens`、`max_completion_tokens` 之间选一项。不漏发、重复发送或误用 `max_output_tokens` |
| C06 | 返回模型名、用量、`stop` 或 `length`，响应头和正文 ID 不同 | 文本、实际模型、结束原因、输入和输出 Token 一致。`ResponseId` 取正文 ID，`ProviderRequestId` 优先取响应头，缺失时回退正文 ID。缺用量为 `null`，合计冲突保留原值，计数超出计费范围必须明确失败，不能截断或回绕 |
| C07 | HTTP 200，顶层 `error`、首个 choice 的 `error` 或 `finish_reason=error`，同时带部分文本 | 抛 `AIProviderException`，错误码 `ProviderUnavailable`，保留状态 200、请求标识，非瞬时，不返回部分答案、不重试。普通响应无有效 choice 单独按 `ResponseInvalid` 验收 |
| C08 | HTTP 400 明确不支持格式、普通 400、401/403、429、5xx、内容安全拒绝。所有已接入 SDK 的 Chat Completions 端点另测 200 中带正文的拒答和 `content_filter` | 分别核对 `UnsupportedResponseFormat`、`InvalidRequest`、认证错误、限流、上游故障和内容安全异常。只有确认不支持格式才允许上层降级。Schema 关键字、嵌套字段和无关参数出错时返回 `InvalidRequest`。保留状态、请求标识、瞬时标志和 `RetryAfter`，日志不输出正文或密钥。拒答不得交付同帧文字或执行工具 |

例如 C03，下面只列出需要逐字段核对的请求片段。重复执行一次，将 `strict` 改为 `false`，检测适配器是否把它固定成默认值。

```json
{
  "response_format": {
    "type": "json_schema",
    "json_schema": {
      "name": "answer",
      "strict": true,
      "schema": {
        "type": "object",
        "properties": { "answer": { "type": "string" } },
        "required": ["answer"],
        "additionalProperties": false
      }
    }
  }
}
```

<a id="sse"></a>

### 4.2 Chat Completions 流式 SSE

以下样本覆盖四个 Provider 共用的 [Chat Completions 流式入口](../src/Shared/OpenAIChat/OpenAIChatStream.cs)。测试在 HTTP 层拆分字节，覆盖 Unicode、多字节边界、BOM、跨缓冲区 CRLF 和最后一行没有换行符。

```text
data: {"choices":[{"delta":{"content":"好"}}]}

data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

data: {"choices":[],"usage":{"prompt_tokens":2,"completion_tokens":1,"total_tokens":3}}

data: [DONE]
```

| 编号 | 样本变体 | 必须断言 |
|---|---|---|
| S01 | 上述完整样本 | 请求带 `stream=true` 和 `stream_options.include_usage=true`。消费者收到一次“好”，读完整个枚举后得到 `stop` 和用量 2/1/3。允许分帧，同一结束原因或累计用量只处理一次，冲突不得静默覆盖 |
| S02 | 仅 `[DONE]`，或只有 `finish_reason=length` 后正常 EOF | 保留明确的 `length`。P2 已接受仅 DONE 的端点仍须识别显式标记。若 SDK 隐藏该信号，按下文处理 |
| S03 | 空流、仅心跳、只发文本后 EOF，未出现任何完成信号 | `ResponseInvalid`，不确认成功，已交付文本不重复。不得将枚举自然结束一律视为成功 |
| S04 | 已交付文字后再注入 C07 任一错误帧，后面附 `[DONE]` | 只保留先前交付的文字，错误帧内容不交付，整个请求标记为失败，不重新请求 |
| S05 | 插入空增量、仅用量帧、非法 choice 或损坏 JSON | 空增量不形成新文本。用量帧不覆盖先前文本。非法结构和损坏 JSON 明确失败，允许解析异常的派生类型，不伪造正常结束 |
| S06 | 等待下一帧时取消、整体流超时、消费者提前退出、释放异常 | 区分调用方取消和 `AITimeoutException`。响应、枚举器和并发名额均释放。提前停止不算 Provider 故障，已有异常不被次要清理异常覆盖 |

**S02 与 S03 必须成对验证。** 优先使用 SDK 的完成原因。若端点只发 `[DONE]` 且现有契约要求接受，先验证官方接口可否提供原始事件，必要时在传输层只识别完整 SSE 结束事件。禁止按任意字节子串匹配、把空流当作成功或将自然 EOF 当作 `stop`。若无法安全区分，保留该端点流式实现。只有确认端点保证提供完成原因并完成调用方变更评审后，才可对该端点采用缺失完成原因即失败的规则。

<a id="responses"></a>

### 4.3 Azure Responses

[Responses 实现](../src/MS.Microservice.AI.Azure/AzureResponses.cs) 使用 SDK 的请求和事件类型。[Azure Responses 契约](https://learn.microsoft.com/en-us/rest/api/microsoft-foundry/azureopenai/responses?view=rest-microsoft-foundry-v1)允许文本输入采用内容数组。请求测试检查角色、顺序与每段文本。输出消息要求 `role: "assistant"`，缺失角色按损坏响应处理。MEAI 的枚举结束不能证明响应完整，只有终态能确认成功或达到输出上限。仅收到 `[DONE]` 时，R04 必须失败。

| 编号 | 输入或故障 | 必须断言 |
|---|---|---|
| R01 | 普通和流式请求 | 选定部署名写入 `model`，路径为 `/openai/v1/responses`。每次传完整 `input`，`store=false`，使用 `max_output_tokens`，不隐式带入历史会话 |
| R02 | 文本、JSON Object、具名 Schema | 结构化请求使用 `text.format`。Schema 的 `type/name/schema/strict` 直接放在 format 中，不使用 Chat Completions 的嵌套结构。文本路径省略无关格式 |
| R03 | `response.output_text.delta` 后收到 `response.completed`，或仅终止事件携带全文 | 有增量时不重复交付全文。无增量时从终态补发文本。按消息及内容顺序拼接 `output_text`，只确认一次完成，取终态用量 |
| R04 | `response.incomplete`、无终态 EOF、仅 `[DONE]`、事件超长 | `max_output_tokens` 映射 `length`，`content_filter` 映射内容安全拒绝。未知完成状态、缺失终态和超限均不得成功。多行 `data:` 按整条事件累计检查 |
| R05 | `response.failed`、`error`、`response.refusal.delta/done`、正文拒答或损坏 JSON | 按错误码检查限流、非法输入、内容安全和上游故障。没有请求号但已收到 HTTP 状态时保留发送依据。已交付文本后不重试 |

<a id="transport"></a>

### 4.4 传输、治理和资源释放

| 编号 | 用例 | 验收标准 |
|---|---|---|
| T01 | 普通请求 `MaxRetryAttempts=2`，持续 503，另测 429 后成功 | 前者恰好发送 3 次，后者 2 次。每次重建请求，目标和内容一致。验证 `Retry-After` 秒数与日期。认证错误、明确不可重试错误和调用方取消不触发重试 |
| T02 | 成功和错误正文分别达到上限、超过 1 字节、错误长度头、预缓冲内容 | 按实际字节应用 `MaxResponseBytes` 与 `MaxErrorResponseBytes`，包括流式握手失败。合法边界通过，超限返回不可重试的 `ResponseInvalid`。不能先无限读取再检查字符串 |
| T03 | SSE 数据、注释、空白行分别达到上限或超过 1 字符 | 解析或忽略前执行 `MaxStreamLineCharacters`。合法行在边界处可读，超限停止。首个合法文本块可在 HTTP 流结束前交付 |
| T04 | 同容器同名 Provider 并发上限为 1，流未释放时发起 TTS，再取消等待者 | 同名不同大小写共用名额。等待者取消不误放行。枚举器释放后下一次调用能进入。不同 Provider、不同容器互不占用 |
| T05 | 限流、熔断、报告器异常、主动取消 | 现有治理路径按 Provider 和模型计数。被拒绝时零发送。启用成本报告后，已进入执行的普通调用只报告一次，重试不重复报告。关闭时零报告。报告器失败不改变模型结果，主动取消不计熔断失败 |
| T06 | 普通客户端与 Agent 客户端共存，注入重定向、断连和缺失用量 | Agent 物理请求不超过 1 次，不能自动跟随重定向。以实际发送和响应证据核实费用。不同路由间不共享凭据、历史、缓存和可变选项 |

主要回归入口为 [AIHttpExecutionTests](../test/MS.Microservice.AI.Core.Tests/AIHttpExecutionTests.cs)、[AIResponseBudgetTests](../test/MS.Microservice.AI.Core.Tests/AIResponseBudgetTests.cs)、[AIConcurrencyLeaseTests](../test/MS.Microservice.AI.Core.Tests/AIConcurrencyLeaseTests.cs)、[AIProviderConcurrencyTests](../test/MS.Microservice.AI.Core.Tests/AIProviderConcurrencyTests.cs)、[AIProductionPipelineTests](../test/MS.Microservice.AI.Core.Tests/AIProductionPipelineTests.cs) 和 [AIProductionReadinessTests](../test/MS.Microservice.AI.Core.Tests/AIProductionReadinessTests.cs)。

<a id="verification"></a>

## 5. 验证与回退

### 5.1 可重复执行的检查

从仓库根目录执行。先按下表准备隔离数据库。每条命令须成功后再执行下一条。源码、依赖、SDK 或配置变化后重建，`--no-build` 只复用同一版本的 Release 产物。

```powershell
$ai = 'MS.Microservice.AI/MS.Microservice.AI.slnx'
dotnet restore $ai --configfile nuget.config
dotnet build $ai -c Release --no-restore
dotnet test $ai -c Release --no-build --logger trx --results-directory artifacts/meai/ai
```

[P2 验收记录](../../docs/validation/T-20261224-MEAI/summary.md)末尾提供两组离线筛选命令，分别复核 SDK 差异与生产行为。仓库保留特征测试，未保留完整临时候选。上述筛选只复现历史范围。P2.1 起按当前测试名核对发现数量，再运行完整 AI 测试。

| 时机 | 追加检查 |
|---|---|
| P0、P1 复现及 P5 发布前 | 七个发布包分别做 API 对照。旧调用方重新编译一次，再用未经重编译的旧程序加载新程序集，核实实际加载版本 |
| P2.1、P2.2、P3 | 按供应商和 API 分组运行矩阵，记录普通、流式的独立结果。在独立构建中用同一组故障脚本对照基线与候选。另跑该供应商媒体测试 |
| P4、P5 | 另建并运行 [示例测试](../../test/MS.Microservice.Samples.AgentHarness.Tests/MS.Microservice.Samples.AgentHarness.Tests.csproj) 和 [架构测试](../../test/MS.Microservice.Architecture.Tests/MS.Microservice.Architecture.Tests.csproj)。核对旧快照待批、未确认写入、暂停、完成四种情况 |
| 恢复验收及最终交付 | 按 [专用 PostgreSQL 验收说明](../README.md#验证数据库恢复) 设置隔离测试库，执行 [恢复检查脚本](../../build/test-agent-harness-postgres.ps1)。普通测试返回 0 但数据库用例全跳过不算通过。按 [CI](../../.github/workflows/dotnet-ci.yml) 验证根解决方案、包及相关门禁 |

### 5.2 记录与决策

每条结果记录基线与候选提交、包版本、Provider、API、实现、入口、用例编号、预期、实际、物理发送次数、完成依据、用量、异常、释放状态和脱敏证据路径。测试报告按阶段、实现和运行次数分目录保留，避免第二次运行覆盖第一次失败。

- **PASS** 表示适用条件全部满足。**FAIL** 表示观察到契约差异。**BLOCKED** 表示环境或权限阻止验证。**PARTIAL** 表示只验证了部分目标。未运行的用例单列。
- 对照传输验证客户端行为，真实端点验证供应商接受的协议。未调用真实端点时只报告离线结论。需要真实请求时使用获准的资源和合成输入，单列费用及外发范围。
- 每个生产版本对同一操作只保留一条执行路径。发现重复发送、未授权数据外发、错误变成功、超限继续读取或成本失真，停止该路径的新调度。保留已发请求的记录，不在失败回调里切换客户端重发。
- 回退时先停新调度，整组恢复前一版应用、配置与依赖，核验后再接收新请求。未完成的 Agent 运行要先核对路由、运行版本和未决动作，使用兼容宿主按原操作键查证。禁止清空快照、重置预算或换键重跑。用相同故障样本复验回退路径。

<a id="sources"></a>

## 6. 设计依据

- 百炼的 [OpenAI 兼容接口](https://help.aliyun.com/zh/model-studio/qwen-api-via-openai-chat-completions)、[流式输出](https://help.aliyun.com/zh/model-studio/stream)和[错误码](https://help.aliyun.com/zh/model-studio/error-code)说明了 Qwen 的请求、尾帧用量和内容审核错误。根据[兼容性升级说明](https://help.aliyun.com/zh/model-studio/api-compatibility-upgrade-notice)，不同模型的 `max_tokens` 计数范围可能不同。切换模型时仍需查证推理 Token 是否占用上限。
- DeepSeek 的[首次调用说明](https://api-docs.deepseek.com/zh-cn/quick_start/your_first_api_call/)和 [Chat Completions 参考](https://api-docs.deepseek.com/zh-cn/api/create-chat-completion/)说明了 OpenAI 兼容接口、`max_tokens`、流式用量和生成中断原因。[JSON Output](https://api-docs.deepseek.com/zh-cn/guides/json_mode/)说明 JSON Object 的使用条件。
- 微软的 [Azure OpenAI v1 SDK 说明](https://learn.microsoft.com/en-us/azure/foundry/openai/supported-languages) 给出 .NET `ChatClient` 示例，`model` 取 Azure 部署名。[Chat REST 参考](https://learn.microsoft.com/en-us/rest/api/microsoft-foundry/azureopenai/chat?view=rest-microsoft-foundry-2024-10-21) 列出 `api-key`、`max_completion_tokens` 和已弃用的 `max_tokens`。只在部署配置明确指定时发送后者。

- [OpenAI .NET SDK 流式示例](https://github.com/openai/openai-dotnet#how-to-use-chat-completions-with-streaming) 与 [Chat Completions 流式事件](https://developers.openai.com/api/reference/resources/chat/subresources/completions/streaming-events) 用于核对增量、完成原因和独立用量帧。

- [模块设计](design.md)、[Core 运行约束](../src/MS.Microservice.AI.Core/README.md)、[Agent 运行与升级指南](../../docs/agent-harness-v1/getting-started.md) 给出当前行为和历史兼容要求。
- 微软的 [MEAI 组件说明](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai)、[IChatClient 契约](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.ichatclient) 与 [结构化输出 API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.chatclientstructuredoutputextensions.getresponseasync) 用于区分标准交换类型、可选中间件和应用校验。
- 版本依据为 [Abstractions 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI.Abstractions/11.0.1)、[MEAI 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI/11.0.1) 和 [OpenAI 适配包 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI.OpenAI/11.0.1)。[适配器源码](https://github.com/dotnet/extensions/blob/main/src/Libraries/Microsoft.Extensions.AI.OpenAI/OpenAIChatClient.cs) 的主分支会继续变化，验收以锁定版本实际发出的请求为准。
- [OpenAI .NET SDK 的自动重试说明](https://github.com/openai/openai-dotnet#automatically-retrying-errors) 解释为何要检查最底层发送次数。不能仅凭外层重试配置判断总发送上限。
