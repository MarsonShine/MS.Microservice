# MS.Microservice.AI 引入 Microsoft.Extensions.AI 的分阶段设计

设计提案 · 2026-12-24 · 源码基线 `effe971` · 目标框架 `net11.0`

**实施结论（2026-12-24）**　P0～P2 已完成。聊天入口直接改用 `IChatClient`，删除 7 个旧类型。生产 C# 从 13,674 行降到 13,326 行，净减 348 行（2.54%）。其中 176 行来自标准契约替换，172 行来自精简共享 HTTP 实现。调用方必须迁移并重新编译，固定历史 API 检查仍失败。

**暂不进入 P3。** 用实际 SDK 验证 OpenAI Chat Completions 后，普通请求需修正字段并预检响应才通过 27 项测试。流式专测 13 项均未通过，枚举结果无法区分仅收到 `[DONE]` 与空流。生产保留一条能检查原始协议的路径，SDK 只在[对照测试](../test/MS.Microservice.AI.OpenAI.Tests/SdkChatParityTests.cs)中使用。详见[分阶段验收及发布条件](../../docs/validation/T-20261224-MEAI/summary.md)。

以下为原始提案。按本次追加要求，旧入口共存、兼容期、双注册和运行期开关均已取消。P1 已同步迁移受影响的仓库调用方。P2 以[协议矩阵](#protocol)核验最终选定的实现。下文的估算与预定落点供复盘使用。

[范围与收益](#scope) · [调用边界](#boundary) · [阶段总览](#plan) · [协议验收矩阵](#protocol) · [验证与回退](#verification) · [资料](#sources)

<a id="scope"></a>

## 1. 改造范围与收益

### 1.1 哪些工作交给微软维护

Microsoft.Extensions.AI（下称 MEAI）提供模型交互类型和客户端组合机制。真正替换 HTTP 请求、JSON 和流式解析时，还需要提供商 SDK 及适配包。两项改造分别验收，避免引入标准接口后误以为原传输实现已经可以删除。

| 范围 | 现有职责 | 目标与保留条件 |
|---|---|---|
| [AI.Abstractions](../src/MS.Microservice.AI.Abstractions/) | 五种能力的客户端、Provider、DTO、统一异常、治理契约 | 新 Chat 调用使用 MEAI 类型。兼容期保留已发布的类型、方法、构造函数和异常语义。语音、图像另评 |
| [AI.Core](../src/MS.Microservice.AI.Core/) | 路由、配置、治理、兼容协议实现 | 继续解析场景和模型，执行限流、熔断、成本报告及响应限制。只在提供商验证通过后移除重复协议实现 |
| [OpenAI](../src/MS.Microservice.AI.OpenAI/) · [DeepSeek](../src/MS.Microservice.AI.DeepSeek/) · [Qwen](../src/MS.Microservice.AI.Qwen/) | 兼容端点注册、凭据、能力差异 | 先验证 OpenAI，再逐个验证兼容端点。保留 Qwen 参考图协议及 DeepSeek 的能力限制 |
| [Azure](../src/MS.Microservice.AI.Azure/) | 部署选择、两种聊天 API、Speech 和图像协议 | 分开验收 Chat Completions 与 Responses。保留资源映射、部署选择、SSML 及图像 API 差异 |
| [QuestionGeneration](../src/MS.Microservice.AI.QuestionGeneration/) | 出题、审查、修复、严格 JSON 校验 | 可改模型调用，保留输入边界、格式能力缓存、修复白名单、预算、去重和宿主提交时机 |
| [AgentHarness](../src/MS.Microservice.AI.AgentHarness/) 及其余四个配套项目 | 模型提案、授权、写入、核对、审计、持久化 | 只在 [Adapters](../src/MS.Microservice.AI.AgentHarness.Adapters/) 增加可选网关。内核、契约、PostgreSQL 和迁移工具保持现有依赖方向 |

本轮不引入 Microsoft Agent Framework，不增加自动工具调用、跨供应商故障转移、会话记忆或响应缓存。模型输出依然由应用校验，模型不能指定执行身份、供应商凭据或审批结果。

### 1.2 代码量与删除条件

按 `MS.Microservice.AI/src` 下 Git 跟踪的 C# 文件统计物理行，包含空行和注释，排除测试、样例及生成物。12 个生产项目共 146 个文件、13,674 行。基础设施六个项目共 7,967 行，QuestionGeneration 1,886 行，AgentHarness 五个项目 3,821 行。

| 高度重叠的实现 | 基线行数 | 最早可收敛的时机 |
|---|---:|---|
| Chat 客户端、Provider、消息、请求、响应、格式、流块、用量共 8 个文件 | 335 | 兼容期只减少新代码对旧类型的依赖。`AIUsage` 仍有媒体和成本报告调用方 |
| [OpenAICompatibleChatProviderBase.cs](../src/MS.Microservice.AI.Core/OpenAICompatibleChatProviderBase.cs) | 676 | 四条 Chat Completions 路径都退出基类后。文件末尾约 196 行协议 DTO 已含在 676 行内 |
| [AzureResponsesChatAdapter.cs](../src/MS.Microservice.AI.Azure/AzureResponsesChatAdapter.cs) | 368 | Azure Responses 的普通响应和事件流分别达标后 |
| 五个 `RoutingAI*Client` 及 [DefaultAIProviderFactory.cs](../src/MS.Microservice.AI.Core/DefaultAIProviderFactory.cs) | 370 | 仅收拢重复执行逻辑，继续区分未注册和不支持该能力 |
| 媒体契约及五个媒体协议基类 | 641 + 719 | 需要另行验证媒体接口稳定性和供应商协议，不计入 Chat 交付 |
| 出题模型客户端、严格 JSON 契约及 Harness 模型网关 | 278 + 118 + 137 | 只收拢通用转换，保留领域校验及发送事实 |

**先核算净变化。** P1 预计增加 100～180 行适配。若四条 Chat Completions 路径全部迁移，用 350～550 行新实现替换 676 行，预计净减 126～326 行。若 Azure Responses 也可替换，用 220～340 行替换 368 行，预计再减 28～148 行。三项合计从增加 26 行到减少 374 行。未包含尚未测量的上层调整和新增测试。只切换 OpenAI 时不能扣除共享基类的 676 行。

每阶段记录基线和候选的生产文件数、物理行数、手写协议类型数、项目及包依赖数量。分开列出新增、删除、迁移和兼容代码。测试单列。若为了兼容而需要重写同样的解析器，优先交付标准接口，保留已验证的传输。

<a id="boundary"></a>

## 2. 调用边界与契约

### 2.1 谁负责一次调用

下图展示迁移顺序。P1 用现有实现服务标准入口。P2～P3 仅替换选定的底层协议。P4 的目标是让两个入口汇入同一执行路径。每次请求只能选中一个传输实现。

```mermaid
flowchart TB
    subgraph Early["P1 · 用现有协议验证标准入口"]
        E1["新调用方 IChatClient"] --> E2["兼容适配器"]
        E2 --> E3["现有 RoutingAIChatClient"]
        E4["旧调用方 IAIChatClient"] --> E3
        E3 --> E5["原路由、治理和 Provider"]
    end
    subgraph Target["P4 · 两个入口共用执行策略"]
        N1["新调用方 IChatClient"] --> R["校验并解析一次模型"]
        N2["旧调用方 IAIChatClient"] --> N3["保留旧字段和异常语义"]
        N3 --> R
        R --> G["普通请求治理和并发控制"]
        G --> D{"已解析的协议实现"}
        D -->|已验证| S["官方 SDK"]
        D -->|保留原协议| H["原 HTTP 实现"]
    end
```

图中只画普通调用。AgentHarness 在内核预留后直接使用受限模型通道，详见 [P4](#p4)。旧版 [ChatModelGateway](../src/MS.Microservice.AI.AgentHarness.Adapters/ChatModelGateway.cs) 直接接收已解析模型和 `IAIChatProvider`，不经过 `RoutingAIChatClient`。接入时不得悄悄增加一次场景选择、策略调用或费用报告。

| 层次 | 责任 | 禁止出现的重复行为 |
|---|---|---|
| 宿主与 [模型解析器](../src/MS.Microservice.AI.Core/DefaultAIModelResolver.cs) | 确认场景、Provider、模型别名、实际部署、超时和重试上限 | 重试时切换部署，或由模型内容指定路由 |
| [AIProductionPipeline](../src/MS.Microservice.AI.Core/AIProductionPipeline.cs) | 普通请求按 Provider 和模型应用熔断、限流和成本报告，流式报告在枚举结束或释放时完成 | 新旧入口各包一层管线。报告器故障不能改变原始结果 |
| [AIProviderConcurrency](../src/MS.Microservice.AI.Core/AIProviderConcurrency.cs) | 同一容器内，同名 Provider 的 Chat 和媒体共享名额，覆盖所有重试及流式枚举 | 外层和旧 Provider 重复领取同一信号量，导致并发上限为 1 时自锁 |
| [AIHttpExecution](../src/MS.Microservice.AI.Core/AIHttpExecution.cs) 或等价执行层 | 普通请求保留项目重试分类和次数，逐次新建请求。流式只允许在交付前按原握手规则重试 | SDK、HTTP Handler、MEAI 故障转移与外层叠加重试 |
| [AgentBudget](../src/MS.Microservice.AI.AgentHarness/AgentBudget.cs) 与 [AgentRuntime](../src/MS.Microservice.AI.AgentHarness/AgentRuntime.cs) | 一次网关调用最多发送一次。新尝试由内核批准并重新预留 | 在 SDK 或网关内降级格式、重试、换模型或执行工具 |

普通调用的成本报告是观测数据。Agent 的费用预留、结算和运行状态由内核保存。两条路径分别计数，不能用遥测结果反推请求是否已经发出。

### 2.2 标准类型映射

| 旧类型或字段 | MEAI 目标 | 兼容要求 |
|---|---|---|
| `IAIChatClient.GetResponseAsync`、`StreamAsync` | `IChatClient.GetResponseAsync`、`GetStreamingResponseAsync` | 保留旧方法签名、返回类型、取消令牌、同步校验和异步枚举行为。新客户端按 DI 所有权释放 |
| `AIChatMessage(Role, Content)` | `ChatMessage`、`ChatRole`、文本内容 | 保持消息顺序、角色和文本边界。P1 遇到不支持的工具、文件、非文本内容或选项，在发送前明确拒绝，禁止静默丢弃 |
| `AIChatRequest` | 消息列表与 `ChatOptions` | 映射 `ModelId`、`MaxOutputTokens`、`Temperature`、`TopP`。后两项从 `double?` 到 `float?` 有精度差异，旧入口必要时保留原值直到序列化 |
| `Provider`、`Scenario`、`RequestId`、`Timeout`、`Metadata` | 可信路由、调用上下文和经过筛选的属性 | 不把控制字段写进提示词或透传到供应商正文。禁止从任意 `AdditionalProperties` 覆盖凭据、端点或重试策略 |
| `AIChatResponseFormat` | `ChatResponseFormat.Text`、`Json`、`ChatResponseFormatJson` | 单独保留 `Strict`。核对发出的 JSON，不能只断言选项对象。协议规则见 [C02～C04](#chat) |
| `AIChatResponse` | `ChatResponse`、`ChatFinishReason` | 保留实际模型、文本、结束原因和 Provider。区分本地请求号、HTTP 请求号与模型响应 ID |
| `AIChatStreamChunk` | `ChatResponseUpdate`、`UsageContent` | 旧入口在确认协议成功后仅发一个 `IsFinal`。用量可能晚于结束原因，禁止见到第一个结束原因就停止读流 |
| `AIUsage` | `UsageDetails` | 可空 `long` 转旧 `int` 前检查范围。保留原始未知状态，禁止溢出回绕或据零值退费。旧 DTO 的默认值按原规则转换 |
| `IAIChatProvider` | 实现或持有已选定的 `IChatClient` | 兼容期保留 `Name`、已解析路由、工厂和自定义 Provider 注册。单纯注入同一个无名客户端无法表达全部部署 |

**两个边界样例。** 旧入口可传 `Temperature = 1.99999999`，转成单精度有可能变成不合法的 `2`。验收时比较最终数值及错误时机。供应商返回 `x-request-id = req-7`、正文 `id = resp-9` 时，旧 `ProviderRequestId` 为 `req-7`，新接口保留可获得的 `ResponseId = resp-9`。如果已丢失正文 ID，标准入口可留空，不能用请求号冒充。

### 2.3 包依赖与生命周期

- 以 [Directory.Packages.props](../../Directory.Packages.props) 集中管理版本。P1 只在需要标准类型的项目引用 `Microsoft.Extensions.AI.Abstractions`。需要 Builder 或遥测时才加 `Microsoft.Extensions.AI`。旧 `AI.Abstractions` 暂不引入 SDK。
- P2 在 `AI.OpenAI` 引用 `Microsoft.Extensions.AI.OpenAI`。先按 11.0.1 与 OpenAI 2.15.0 建立对照，记录实际还原版本。只有第二个供应商验证能共享实现时，才评估独立 `AI.OpenAICompatible` 包。依赖方向为供应商引用兼容包，兼容包引用 Core，Core 不反向引用供应商。
- 本机 11.0.1 程序集的 `IChatClient` 与 Chat Completions 适配无实验标记。`RoutingChatClient`、`OrderedFailoverChatClient`、语音和图像客户端标有 `MEAI001`，Responses 适配标有 `OPENAI001`。不把实验接口放入稳定公共 API，不全仓关闭诊断。升级时重新核对。
- 客户端按宿主容器和已配置的供应商、资源、部署、API 类型复用。避免以用户输入、请求 ID 或密钥作为无界缓存键。单次调用复制可变选项，保持消息和凭据隔离。调用方只释放自己创建的资源，流式枚举器必须及时释放。

<a id="plan"></a>

## 3. 分阶段实施计划

文件表以 `MS.Microservice.AI` 为根。`Core/` 表示 `src/MS.Microservice.AI.Core/`，`OpenAI.Tests/` 表示 `test/MS.Microservice.AI.OpenAI.Tests/`，其他项目同理。阶段编号表示依赖顺序。P3 各供应商可独立保留旧实现，P4 也可以在 P1 接口上验证。

| 阶段 | 交付与决策 | 预计人日 |
|---|---|---:|
| [P0](#p0) | 冻结旧调用方、协议样本和故障基线 | 1～2 |
| [P1](#p1) | 新调用方使用标准接口，传输不变 | 2～3 |
| [P2](#p2) | OpenAI Chat Completions 双实现对照，决定是否扩展 SDK | 3～5 |
| [P3](#p3) | 逐个迁移兼容端点，Azure Responses 单独决策 | 3～6 |
| [P4](#p4) | 出题、Agent 和样例接入，核对一次调用的实际成本 | 3～5 |
| [P5](#p5) | 切换已通过的路径，删除无引用实现，复验发布包和回退 | 2～4 |

合计 14～25 人日。优先以 6～10 人日完成 P0～P2。估算不含真实供应商大规模测试、媒体迁移、旧主版本退出和新增工作流。

<a id="p0"></a>

### P0　建立可重复的行为基线

| 涉及文件 | 改造内容 |
|---|---|
| [AI 解决方案](../MS.Microservice.AI.slnx)、[发布列表](../../build/pack-release-modules.ps1)、[API 基线](../../build/api-baseline.json)、[兼容检查](../../build/validate-api-compatibility.ps1) | 记录基线提交、SDK、目标框架、依赖图和产物。发布列表中的 AI.Abstractions、Core、OpenAI、Azure、DeepSeek、Qwen、QuestionGeneration 逐包比对。当前通用基线只列出 AI.Core |
| [OpenAIChatProviderTests.cs](../test/MS.Microservice.AI.OpenAI.Tests/OpenAIChatProviderTests.cs)、[AzureResponsesChatTests.cs](../test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs)、[AIResponseBudgetTests.cs](../test/MS.Microservice.AI.Core.Tests/AIResponseBudgetTests.cs) | 复用已有受控 HTTP 传输。补充通用样本和观测记录，建议放在新增的 `test/Shared/ChatProtocolCases.cs`，按测试项目共享源文件，不使生产包引用测试组件 |
| [RoutingAIChatClientTests.cs](../test/MS.Microservice.AI.Core.Tests/RoutingAIChatClientTests.cs)、[DefaultAIModelResolverTests.cs](../test/MS.Microservice.AI.Core.Tests/DefaultAIModelResolverTests.cs)、[ModelBoundaryTests.cs](../test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs) | 固定路由优先级、验证时机、发送次数、用量和异常。保存自定义 Provider、手动构造客户端、DI 注册、单步恢复等旧调用方 |

**验收**

1. 在原实现上运行第 4 节适用用例。每个用例能记录请求方法、目标、脱敏头、JSON、发送次数、交付顺序、最终状态、错误类型与资源释放。实际结果和预期分列，缺失覆盖明确标记。
2. 构造一个正常样本和对应的失败样本，例如删掉唯一结束标记。测试必须能识别差异。移除 `strict`、额外发一次请求或重复输出一段文本时，对照检查也应失败。
3. 保存可重新编译的旧调用方源码和已编译产物，记录加载的程序集版本。使用合成数据和假密钥，禁止保存真实请求正文、凭据或用户材料。
4. 发现原行为与文档不一致时记录差异并单独决策，不在协议迁移中顺便改写原验收预期。

<a id="p1"></a>

### P1　提供标准 Chat 入口，保持旧传输

| 涉及文件 | 改造内容 |
|---|---|
| [中央依赖](../../Directory.Packages.props)、[Core 项目](../src/MS.Microservice.AI.Core/MS.Microservice.AI.Core.csproj) | 引入标准抽象。检查旧包传递依赖，确保纯 Core 消费者无需 OpenAI SDK |
| [AIServiceCollectionExtensions.cs](../src/MS.Microservice.AI.Core/AIServiceCollectionExtensions.cs)、[AIBuilder.cs](../src/MS.Microservice.AI.Core/AIBuilder.cs) | 提供显式启用的标准客户端注册。默认客户端不覆盖宿主已有的 `IChatClient`。场景客户端由宿主提供固定场景，服务注册不与 Provider 同名互相解析 |
| 新增 `Core/Chat/LegacyChatClientAdapter.cs`、`Core/Chat/ChatContractMapper.cs` | 实现 `IChatClient`。按 2.2 节把受支持输入映射到旧请求，调用原 `IAIChatClient`，将结果或流式块映射回来。按接口实现 `GetService` 和释放行为，禁止释放由容器共享的内部服务 |
| [RoutingAIChatClient.cs](../src/MS.Microservice.AI.Core/RoutingAIChatClient.cs)、[AIRequestValidator.cs](../src/MS.Microservice.AI.Core/AIRequestValidator.cs)、[DefaultAIProviderFactory.cs](../src/MS.Microservice.AI.Core/DefaultAIProviderFactory.cs) | 保持现有行为作为对照，复用原校验和管线。保留无配置、禁用、未注册、能力不支持的错误区别 |
| 新增 `Core.Tests/ChatContractMappingTests.cs`、[DependencyInjectionTests.cs](../test/MS.Microservice.AI.Core.Tests/DependencyInjectionTests.cs) | 覆盖字段、精度、缺失值、取消、处置、注册顺序、多个容器及旧 Provider 扩展点 |

**验收**

- 同一组普通文本、JSON、Schema 和文本流样本分别通过旧入口及新入口，最终目标、必要请求字段、文本、用量和异常一致。旧 `IsFinal` 与标准事件流分别按自身契约断言。
- 模型显式覆盖、场景键大小写、未知场景回退到 `Default`、仅指定 Provider 未指定 Model 都有测试。旧路径不接受的流式结构化请求仍在发送前拒绝。
- 并发请求共用客户端时，修改一个请求的选项不会污染下一个请求。保留宿主提前注册的客户端，旧应用不启用新注册也能继续工作。
- 旧 API 无删除，新入口只经过一次原管线。测试覆盖 [治理要求](#transport) T01～T06。失败时移除新入口注册即可回到原行为。

<a id="p2"></a>

### P2　用 OpenAI 验证官方 SDK 能否承担标准协议

| 涉及文件 | 改造内容 |
|---|---|
| [OpenAI 项目](../src/MS.Microservice.AI.OpenAI/MS.Microservice.AI.OpenAI.csproj)、[OpenAIBuilderExtensions.cs](../src/MS.Microservice.AI.OpenAI/OpenAIBuilderExtensions.cs)、[OpenAIChatProvider.cs](../src/MS.Microservice.AI.OpenAI/OpenAIChatProvider.cs) | 先让测试宿主显式选择 SDK 路径。保留 `AddOpenAI()` 的默认行为、命名 HTTP 客户端和媒体注册。每次调用固定选择，失败时不自动转发给另一实现 |
| 新增 `OpenAI/Chat/SdkChatProvider.cs`、`OpenAI/Chat/SdkChatTransport.cs` | 使用 `OpenAI.Chat.ChatClient.AsIChatClient()`。从已解析配置构造兼容端点、认证、模型和选项。把现有 HTTP Handler 接到实际 SDK 传输，关闭 SDK 自动重试，验证重定向设置生效 |
| [OpenAICompatibleChatProviderBase.cs](../src/MS.Microservice.AI.Core/OpenAICompatibleChatProviderBase.cs)、[OpenAICompatibleRequestTarget.cs](../src/MS.Microservice.AI.Core/OpenAICompatibleRequestTarget.cs) | 保留对照入口。逐项核对 `CreateHttpRequestMessage`、`MapResponseFormat`、`ParseChatCompletionResponseAsync`、`ParseStreamAsync`、`ReadChoice`，记录由 SDK 接管或需要保留的差异 |
| [AIResponseReader.cs](../src/MS.Microservice.AI.Core/AIResponseReader.cs)、[AIProviderErrors.cs](../src/MS.Microservice.AI.Core/AIProviderErrors.cs)、[AIHttpExecution.cs](../src/MS.Microservice.AI.Core/AIHttpExecution.cs) | 在 SDK 缓冲或消耗响应前限制大小，保留状态、请求头和错误分类。若 SDK 已抹去原始错误或结束标记，不能靠成功返回的 DTO 猜测 |
| [OpenAIChatProviderTests.cs](../test/MS.Microservice.AI.OpenAI.Tests/OpenAIChatProviderTests.cs)、新增 `OpenAI.Tests/SdkChatParityTests.cs` | 同一传输脚本分别喂给旧实现和 SDK。以传输实际收到的请求及调用方实际读到的流为准，不用模拟的 `IChatClient` 代替协议测试 |

**验收与决策**

1. [C01～C08](#chat)、[S01～S06](#sse)、[T01～T06](#transport) 全部通过。核对旧入口和标准入口，特别检查 `max_tokens`、`strict`、纯用量帧、HTTP 200 内嵌错误及断流。
2. 对每种实现分别注入 429 后成功、持续 503 和调用方取消。核对最底层发送次数。Agent 专用路径再验证请求上限为 1 时无第二次发送。
3. 记录新增适配量、仍需手写的请求或解析逻辑及依赖增量。若标准客户端无法在解析前执行预算或无法区分截断与成功，保留该路径旧实现。普通响应通过而流式失败时必须分别报告，不能宣布整个 Provider 已迁移。
4. 即使 OpenAI 全部通过，仍保留共享基类供其他 Provider 使用。只有此时才决定是否值得扩展到 P3。

<a id="p3"></a>

### P3　按供应商和协议独立切换

每一行均为独立验收单元。前三行复跑 C、S、T 组，最后一行复跑 R、T 组。先确认旧实现使用的真实请求，再记录候选差异。

| 路径与涉及文件 | 改造内容 | 供应商特有验收 |
|---|---|---|
| DeepSeek · [DeepSeekChatProvider.cs](../src/MS.Microservice.AI.DeepSeek/DeepSeekChatProvider.cs)、`DeepSeekBuilderExtensions.cs`、`DeepSeekOptionsValidator.cs` | 使用兼容 SDK 客户端，保留默认地址与自定义地址 | [DeepSeekChatProviderTests](../test/MS.Microservice.AI.DeepSeek.Tests/DeepSeekChatProviderTests.cs) 和 `DeepSeekCapabilitySupportTests`。默认请求为 `https://api.deepseek.com/chat/completions`，JSON Object 正确，仅 `[DONE]` 也有最终块，TTS 请求零发送 |
| Qwen · [QwenChatProvider.cs](../src/MS.Microservice.AI.Qwen/QwenChatProvider.cs)、`QwenBuilderExtensions.cs`、`QwenProviderDefaults.cs` | 保留兼容模式路径和自定义 Header，参考图接口继续走原协议 | [QwenChatProviderTests](../test/MS.Microservice.AI.Qwen.Tests/QwenChatProviderTests.cs) 和 `QwenMediaProviderTests`。请求路径保留 `/compatible-mode/v1/chat/completions`，末尾纯用量帧进入最终结果，参考图和普通编辑的端点、正文及限额不变 |
| Azure Chat Completions · [AzureChatProvider.cs](../src/MS.Microservice.AI.Azure/AzureChatProvider.cs)、[AzureDeploymentRouter.cs](../src/MS.Microservice.AI.Azure/AzureDeploymentRouter.cs)、`AzureBuilderExtensions.cs`、`AzureOptionsValidator.cs` | 在已选部署上创建客户端，保持 `AzureCloud.CHAT` 优先级、资源密钥和 Token 参数选择 | [AzureChatRoutingTests](../test/MS.Microservice.AI.Azure.Tests/AzureChatRoutingTests.cs)、`AzureCloudChatRoutingTests`。首个启用部署、禁用资源、显式别名、无映射、重试固定目标均覆盖。云配置命中后不得悄悄回到旧映射 |
| Azure Responses · [AzureResponsesChatAdapter.cs](../src/MS.Microservice.AI.Azure/AzureResponsesChatAdapter.cs)、`AzureChatProvider.cs`，候选新增 `Azure/SdkResponsesChatAdapter.cs` | 仅在 Azure 内部评估 `ResponsesClient.AsIChatClient(...)`，按选定部署的 `Api` 分派，禁止把 Responses 当作 Chat Completions 解析 | [AzureResponsesChatTests](../test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs) 及 [R01～R05](#responses)。对照完整输入、`store: false`、拒答、终止状态和用量。若实验依赖或行为不满足要求，保留原适配器 |

**退出条件。** 每条路径提交独立对照结果和回退选择。确认所有消费者脱离旧基类后才进入 P5 删除评估。Azure Responses 的结果不阻塞其他已验证路径，也不能作为其他路径通过的证据。

<a id="p4"></a>

### P4　迁移上层调用，核对预算和行为

#### 出题

**涉及文件。** [AIChatQuestionModelClient.cs](../src/MS.Microservice.AI.QuestionGeneration/AIChat/AIChatQuestionModelClient.cs)、[SystemTextJsonQuestionContract.cs](../src/MS.Microservice.AI.QuestionGeneration/Serialization/SystemTextJsonQuestionContract.cs)、[QuestionGenerationServiceCollectionExtensions.cs](../src/MS.Microservice.AI.QuestionGeneration/DependencyInjection/QuestionGenerationServiceCollectionExtensions.cs)。[QuestionGenerationHarness.cs](../src/MS.Microservice.AI.QuestionGeneration/Pipeline/QuestionGenerationHarness.cs) 作为行为基准。

1. 保留旧构造入口与 `IQuestionModelClient`，通过显式注册选择使用场景客户端的实现。Draft、Review、Repair 继续独立选择场景，系统指令和资料分开发送。
2. 现有 `CompleteAsync` 先解析场景，再将显式 Provider 和 Model 交给路由客户端。令场景重试上限为 0、Provider 上限为 2，注入首次 429，先记录原路径实际次数。候选应一次解析并沿用同一生效配置。若两次解析产生不同重试次数，单列兼容性决定，不能顺带修改默认行为。
3. 保留按 Provider 和模型记录的格式支持缓存。仅 `UnsupportedResponseFormat` 允许从 Schema 降为 JSON Object 再降为 Text。`GetResponseAsync<T>` 仅用于已经证明等价的类型，动态响应类型、严格反序列化和领域规则继续由原契约处理。

**验收。** 复跑 [模型客户端测试](../test/MS.Microservice.AI.QuestionGeneration.Tests/AIChatQuestionModelClientTests.cs)、[JSON 契约测试](../test/MS.Microservice.AI.QuestionGeneration.Tests/SystemTextJsonQuestionContractTests.cs)、`QuestionGenerationHarnessTests.cs` 和 `QuestionGenerationDependencyInjectionTests.cs`。连续两次调用同一模型时，第二次跳过已确认不支持的格式，另一模型不受影响。认证失败不降级。截断、拒答、未知字段、代码围栏和多余根内容不能成为成功候选。格式降级的 HTTP 次数与 Harness 的逻辑尝试数分开记录。审查结论不能覆盖阻断性问题，修复不得越过白名单。

#### AgentHarness

**涉及文件。** [ChatModelGateway.cs](../src/MS.Microservice.AI.AgentHarness.Adapters/ChatModelGateway.cs)、[ModelProposal.cs](../src/MS.Microservice.AI.AgentHarness.Adapters/ModelProposal.cs)、[RuntimeContracts.cs](../src/MS.Microservice.AI.AgentHarness.Abstractions/RuntimeContracts.cs)、[DemoModel.cs](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/DemoModel.cs)。候选新增 `AgentHarness.Adapters/ChatClientModelGateway.cs`。不将 MEAI 类型写入内核契约或快照。

1. 显式注入绑定到已解析模型的单次请求客户端。关闭自动重试、重定向、工具执行、缓存、会话追加和自动降级。不能证明单次发送上限的客户端不得用于此入口。
2. 保留 `IModelGateway.Route`、费用上界、指令与数据隔离、输入长度、六字段提案检查、引用步号和模型可见字段。模型返回的工具调用不能直接执行。
3. 在原始响应或错误上下文仍可见时区分确定未发、确认已发和未知。网关只报告可证明的事实，预算由内核结算。保留旧运行的路由和版本含义，输入或模型行为不兼容时拒绝静默续跑。

**验收。** 以 [ModelBoundaryTests.cs](../test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs) 为主，对两种网关运行同一用例。

| 输入或故障 | 必须观察到 |
|---|---|
| 请求预算只剩 1 次，首次返回格式不支持或瞬时错误 | 传输只记录 1 次发送，工具调用 0 次，不能在客户端内重试 |
| 依次返回格式不支持、瞬时错误、有效求助提案，每步重开存储 | 1 次逻辑决策，3 次单步，3 次发送，格式依次为 Schema、JSON、JSON |
| 本地拒绝、发送后断连、已收到状态但 JSON 损坏 | 分别为确定未发、发送未知、确认已发。只有确定未发才可按现有规则释放本次预留 |
| 无用量、矛盾用量、费用超过上界 | 无依据不得退费。超上界保留发送记录和可确认的实际金额，以 `ModelUsageInvalid` 停止 |
| 历史证据撤权、投影失败、伪造控制字段 | 撤权或投影失败时不发送原文。非法提案不触发工具，纠错请求仍只包含允许字段 |

复核 [既有验收记录](../../docs/validation/T-20261223-AGENT-HARNESS-FOLLOWUP/summary.md) 中的 22 条轨迹。比较停止原因、事件顺序、费用、发送次数、批准消费、操作键和独立账本。历史记录只用作对照，不能代替候选版本的验收。

#### 示例和外部调用方

- [教育图像](../../samples/AI/MS.Microservice.Samples.EducationalImages/) 的 `EducationalImageServices.cs`、`PlanGeneratorClient.cs` 可先迁移文本规划。验证显式模型、默认场景和原有图像生成接口。
- [Azure Lab](../../samples/Lab/MS.Microservice.Lab.Azure/) 的 `Program.cs`、`AzureLabScenario.cs` 验证注册、聊天和模型选择，保留语音及图像调用。先在假传输上验收，真实端点另行记录。
- [AI Benchmarks](../../benchmarks/MS.Microservice.AI.Benchmarks/) 验证引用仍可构建。未在相同模型、负载和传输条件下测量时不声明性能收益。

<a id="p5"></a>

### P5　收敛实现并验证回退

| 涉及文件 | 操作与验收 |
|---|---|
| `Core/Chat/LegacyChatClientAdapter.cs`、`Core/RoutingAIChatClient.cs`、`Core/AIServiceCollectionExtensions.cs` | 将兼容入口改为单向调用共同执行逻辑，移除同一路径上 P1 的反向适配。检查 DI 图和实际调用次数，禁止 `IChatClient` 与 `IAIChatClient` 互相解析。旧入口继续支持自定义 Provider |
| `Core/OpenAICompatibleChatProviderBase.cs`、各供应商 Chat 实现、`Azure/AzureResponsesChatAdapter.cs` | 逐一查找继承、引用、DI 注册和测试替身。四条 Chat Completions 路径均通过且没有使用者，才删除基类和私有 DTO。Responses 按 R 组单独决定 |
| `Core/OpenAICompatibleRequestTarget.cs`、`AIResponseReader.cs`、`AIHttpExecution.cs`、`AIProviderErrors.cs` | 检查媒体和 Azure 仍在使用的成员。不得按文件名前缀整批删除。复跑媒体、响应预算和并发测试 |
| `Core/DefaultAIModelResolver.cs`、`DefaultAIProviderFactory.cs`、`RoutingAI*Client.cs` | 仅提取已证明相同的模型选择或执行逻辑。保留能力校验、错误分类、旧构造及旧行为。将独立重构行数与 SDK 替换收益分列 |
| [模块 README](../README.md)、[设计说明](design.md)、[Azure 配置](azure-configuration.md)、[打包脚本](../../build/pack-release-modules.ps1) | 说明如何启用、哪些路径仍用原实现、依赖版本和回退方法。若引入独立兼容包，核对打包顺序与发布产物，可在干净消费项目还原 |

**完成标准。** 每条路径有“已切换、保留原实现、验证受阻”之一及对应证据。已切换路径满足全部适用验收项。旧程序重编译、旧二进制加载、行为对照和回退分别记录。保留旧路径时可切回原注册。删除后使用已验证的前一版整组包回退，不能承诺不存在的运行时开关。删除公共类型、改变配置语义或引入新主版本需要另行设计。

### 后续独立评估　语音与图像

本项不参与 P0～P5 的完成判定。待实验接口稳定或有明确接入需求后，按能力单独评估。

| 范围与文件 | 候选与验收依据 |
|---|---|
| `Abstractions/AITts*.cs`、`Core/OpenAICompatibleTtsProviderBase.cs`、`Azure/AzureSpeechTtsAdapter.cs` | `ITextToSpeechClient`。核对音色、速度、音频格式、MIME 回退、SSML、区域地址和密钥头。保留 Azure Speech 专用协议 |
| `Abstractions/AIAsr*.cs`、`Core/OpenAICompatibleAsrProviderBase.cs`、`Azure/AzureAsrProvider.cs` | `ISpeechToTextClient`。核对 multipart 文件名、语言、提示词、`verbose_json`、时间戳和 Azure 的 JSON 格式限制 |
| `Abstractions/AIImage*.cs`、`Core/OpenAICompatibleImage*ProviderBase.cs`、`Azure/AzureImageProvider.cs`、`Qwen/QwenImageEditProvider.cs` | `IImageGenerator` 用 `OriginalImages` 区分生成和编辑。逐项比对 Mask、Quality、尺寸、数量、URL 和二进制输出、Azure 部署路径与图片字段名。保留 Qwen 专用参考图请求及错误映射 |

媒体验收复用 `OpenAIMediaProviderTests`、`QwenMediaProviderTests`、`AzureAudioRoutingTests`、`AzureSpeechTtsTests`、`AzureImageRoutingTests`、`AzureCloudImageRoutingTests`。确认 `AIBinaryContent`、`AIUsage` 及共享媒体基类的全部消费者迁移后，再讨论旧类型退出。

<a id="protocol"></a>

## 4. 标准协议验收矩阵

**比较实际传输和可见结果。** 使用相同的假时钟、配置、消息和响应字节，分别运行旧路径与候选路径。每次只调用一个实现，禁止在生产环境复制用户请求做对照。JSON 对象按键比较，数组保序，区分缺失、`null` 和默认值。额外 SDK 诊断头可在确认无业务影响后单列。认证头只比较方案和合成凭据是否匹配。

<a id="chat"></a>

### 4.1 Chat Completions 与结构化输出

以 [当前请求映射](../src/MS.Microservice.AI.Core/OpenAICompatibleChatProviderBase.cs#L252)、[错误翻译](../src/MS.Microservice.AI.Core/AIProviderErrors.cs) 和 [请求校验](../src/MS.Microservice.AI.Core/AIRequestValidator.cs) 为基准。

| 编号 | 输入或故障 | 必须断言 |
|---|---|---|
| C01 | 默认端点、自定义基地址、显式模型、场景模型 | POST 到选定端点的 `chat/completions`，路径前缀保留。OpenAI 兼容路径使用 Bearer，Azure 使用所选资源 `api-key`。不串用其他部署凭据 |
| C02 | 普通文本、JSON Object，分别设置和省略采样参数 | 角色、消息顺序及正文一致。文本省略 `response_format`，JSON Object 发 `{"type":"json_object"}`。核对 `temperature`、`top_p`、`stream` 及未配置字段 |
| C03 | 具名对象 Schema，分别指定 `strict=true` 和 `false` | `response_format.type=json_schema`，嵌套 `json_schema.name/schema/strict` 与输入一致。保留 required、枚举、可空字段和 `additionalProperties`，检测 SDK 自动重写 |
| C04 | 缺少 Schema 名、非对象 Schema、空消息、非法数值、结构化流式 | 旧入口抛 `AIConfigurationException`，请求计数为 0。新入口明确拒绝无法无损表达的输入，不自动改成普通文本 |
| C05 | 设置输出上限为 128 | 原普通兼容路径使用 `max_tokens`。Azure 依部署在 `max_tokens`、`max_completion_tokens` 之间选一项。不漏发、重复发送或误用 `max_output_tokens` |
| C06 | 返回模型名、用量、`stop` 或 `length`，响应头和正文 ID 不同 | 文本、实际模型、结束原因、输入和输出 Token 一致。旧请求号优先按响应头规则获取，缺失时按协议回退。无用量、数值溢出和合计冲突分别测试 |
| C07 | HTTP 200，顶层 `error`、首个 choice 的 `error` 或 `finish_reason=error`，同时带部分文本 | 抛 `AIProviderException`，错误码 `ProviderUnavailable`，保留状态 200、请求标识，非瞬时，不返回部分答案、不重试。普通响应无有效 choice 单独按 `ResponseInvalid` 验收 |
| C08 | HTTP 400 明确不支持格式、普通 400、401/403、429、5xx、内容安全拒绝 | 分别核对 `UnsupportedResponseFormat`、`InvalidRequest`、认证错误、限流、上游故障和内容安全异常。只有确认不支持格式才允许上层降级。保留状态、请求标识、瞬时标志和 `RetryAfter`，日志不输出正文或密钥 |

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

样本取自 [流式解析入口](../src/MS.Microservice.AI.Core/OpenAICompatibleChatProviderBase.cs#L329) 所支持的协议。测试在 HTTP 层拆分字节，覆盖 Unicode、多字节边界、BOM、跨缓冲区 CRLF 和最后一行没有换行符。

```text
data: {"choices":[{"delta":{"content":"好"}}]}

data: {"choices":[{"delta":{},"finish_reason":"stop"}]}

data: {"choices":[],"usage":{"prompt_tokens":2,"completion_tokens":1,"total_tokens":3}}

data: [DONE]
```

| 编号 | 样本变体 | 必须断言 |
|---|---|---|
| S01 | 上述完整样本 | 请求带 `stream=true` 和 `stream_options.include_usage=true`。消费者收到一次“好”，旧入口只有一个最终块，原因 `stop`，用量 2/1/3。标准流能取到同一份用量 |
| S02 | 仅 `[DONE]`，或只有 `finish_reason=length` 后正常 EOF | 前者按 `stop` 完成，后者保留 `length`。均只交付一次最终状态，不要求两种标记同时出现 |
| S03 | 空流、仅心跳、只发文本后 EOF，未出现任何完成信号 | `ResponseInvalid`，不发成功终块，已交付文本不重复。不得将枚举自然结束一律视为成功 |
| S04 | 已交付文字后再注入 C07 任一错误帧，后面附 `[DONE]` | 只保留先前交付的文字，错误帧内容不交付，不发成功终块，不重新请求 |
| S05 | 插入空增量、仅用量帧、非法 choice 或损坏 JSON | 空增量不形成新文本。用量帧不覆盖先前文本。非法结构和损坏 JSON 按基线异常处理，不伪造正常结束 |
| S06 | 等待下一帧时取消、整体流超时、消费者提前退出、释放异常 | 区分调用方取消和 `AITimeoutException`。响应、枚举器和并发名额均释放。提前停止不算 Provider 故障，已有异常不被次要清理异常覆盖 |

<a id="responses"></a>

### 4.3 Azure Responses

[Responses 适配器](../src/MS.Microservice.AI.Azure/AzureResponsesChatAdapter.cs#L114) 使用单独的请求格式和事件模型。**同样是只收到 `[DONE]`，S02 应成功，R04 必须失败。**

| 编号 | 输入或故障 | 必须断言 |
|---|---|---|
| R01 | 普通和流式请求 | 选定部署名写入 `model`，路径为 `/openai/v1/responses`。每次传完整 `input`，`store=false`，使用 `max_output_tokens`，不隐式带入历史会话 |
| R02 | 文本、JSON Object、具名 Schema | 结构化请求使用 `text.format`。Schema 的 `type/name/schema/strict` 直接放在 format 中，不使用 Chat Completions 的嵌套结构。文本路径省略无关格式 |
| R03 | `response.output_text.delta` 后收到 `response.completed`，或仅终止事件携带全文 | 有增量时不重复交付全文。无增量时从终态补发文本。按消息及内容顺序拼接 `output_text`，只发一个终块，取终态用量 |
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

## 5. 验证、切换与回退

### 5.1 可重复执行的检查

以下命令供实施阶段使用，从仓库根目录运行。每条命令须成功后再执行下一条。源码、依赖、SDK 或配置变化后重建，`--no-build` 只复用同一版本的 Release 产物。

```powershell
$ai = 'MS.Microservice.AI/MS.Microservice.AI.slnx'
dotnet restore $ai --configfile nuget.config
dotnet build $ai -c Release --no-restore
dotnet test $ai -c Release --no-build --logger trx --results-directory artifacts/meai/ai
```

| 时机 | 追加检查 |
|---|---|
| P0、P1 | 七个发布包分别做 API 对照。旧调用方重新编译一次，再用未经重编译的旧程序加载新程序集，核实实际加载版本 |
| P2、P3 | 按供应商和 API 分组运行矩阵，记录普通、流式的独立结果。用同一组故障脚本检查旧入口和标准入口。另跑该供应商媒体测试 |
| P4、P5 | 另建并运行 [示例测试](../../test/MS.Microservice.Samples.AgentHarness.Tests/MS.Microservice.Samples.AgentHarness.Tests.csproj) 和 [架构测试](../../test/MS.Microservice.Architecture.Tests/MS.Microservice.Architecture.Tests.csproj)。核对旧快照待批、未确认写入、暂停、完成四种情况 |
| 恢复验收及最终交付 | 按 [专用 PostgreSQL 验收说明](../README.md#验证数据库恢复) 设置隔离测试库，执行 [恢复检查脚本](../../build/test-agent-harness-postgres.ps1)。普通测试返回 0 但数据库用例全跳过不算通过。按 [CI](../../.github/workflows/dotnet-ci.yml) 验证根解决方案、包及相关门禁 |

### 5.2 记录与决策

每条结果记录基线与候选提交、包版本、Provider、API、实现、入口、用例编号、预期、实际、物理发送次数、终块数、用量、异常、释放状态和脱敏证据路径。测试报告按阶段、实现和运行次数分目录保留，避免第二次运行覆盖第一次失败。

- **PASS** 表示适用条件全部满足。**FAIL** 表示观察到契约差异。**BLOCKED** 表示环境或权限阻止验证。**PARTIAL** 表示只验证了部分目标。未运行的用例单列。
- 对照传输验证客户端行为，真实端点验证供应商接受的协议。未调用真实端点时只报告离线结论。需要真实请求时使用获准的资源和合成输入，单列费用及外发范围。
- 首次切换按供应商和 API 在宿主组合时选择实现。发现重复发送、未授权数据外发、错误变成功、超限继续读取或成本失真，停止该路径的新调度。保留已发请求的记录，不在失败回调里切换客户端重发。
- 回退时，普通请求从下一次新调用开始使用旧实现。未完成的 Agent 运行要先核对路由、运行版本和未决动作，使用兼容宿主按原操作键查证。禁止清空快照、重置预算或换键重跑。用相同故障样本复验回退路径。

<a id="sources"></a>

## 6. 设计依据

- [模块设计](design.md)、[Core 运行约束](../src/MS.Microservice.AI.Core/README.md)、[Agent 运行与升级指南](../../docs/agent-harness-v1/getting-started.md) 给出当前行为和历史兼容要求。
- 微软的 [MEAI 组件说明](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai)、[IChatClient 契约](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.ichatclient) 与 [结构化输出 API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.chatclientstructuredoutputextensions.getresponseasync) 用于区分标准交换类型、可选中间件和应用校验。
- 版本依据为 [Abstractions 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI.Abstractions/11.0.1)、[MEAI 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI/11.0.1) 和 [OpenAI 适配包 11.0.1](https://www.nuget.org/packages/Microsoft.Extensions.AI.OpenAI/11.0.1)。[适配器源码](https://github.com/dotnet/extensions/blob/main/src/Libraries/Microsoft.Extensions.AI.OpenAI/OpenAIChatClient.cs) 的主分支会继续变化，验收以锁定版本实际发出的请求为准。
- [OpenAI .NET SDK 的自动重试说明](https://github.com/openai/openai-dotnet#automatically-retrying-errors) 解释为何要检查最底层发送次数。不能仅凭外层重试配置判断总发送上限。
