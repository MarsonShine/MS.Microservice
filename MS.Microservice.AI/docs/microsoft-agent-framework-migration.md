# MS.Microservice.AI 通用 Agent 与工作流重构设计

2026-12-24 · 设计基线与实施记录 · .NET 11 · 源码参照 `4a3cfdb`

**运行控制权优先交给 Microsoft Agent Framework（MAF）。** 普通助手直接使用框架 Agent。保修、合同和采购等受约束任务由 MAF Workflows 推进，项目负责授权、预算、审批、可靠写入与领域验收。每条路径只允许一个调度方。首个验证场景是保修查询。

重构的首要收益是降低长期维护通用运行时的成本，提高可靠性、可扩展性和故障定位能力。即使实现行数增加，只要业务行为通过验收、团队实际少维护一套通用机制，仍可采用。各阶段结果见[迁移验收记录](../../docs/validation/T-20261224-MAF/summary.md)。设计中的旧类名用于定位基线。当前只读入口为 ReadOnlyAgent，持久化入口为 AgentWorkflowHost，两者共享 [AgentWorkflow](../src/MS.Microservice.AI.AgentHarness/AgentWorkflow.cs)。

[职责与依赖](#boundaries) · [能力对照](#capabilities) · [实施顺序](#stages) · [单步执行](#single-step) · [审批与恢复](#recovery) · [五类业务验收](#scenarios) · [质量与切换](#acceptance) · [规模估算](#size)

<a id="boundaries"></a>

## 1. 架构决策与范围

以 [Agent Harness V1.1 的执行契约](../../docs/agent-harness-v1/contracts-and-acceptance.md) 和[可靠性加固计划](../../docs/agent-harness-v1/v1.1-hardening-plan.md)为行为参照。与早期评估相比，目标从“内核推进、框架生成提案”调整为“框架推进、业务组件把关”。原类名、项目布局和快照结构都可以调整。

| 运行类型 | 推进与调度 | 业务边界 |
|---|---|---|
| 普通助手 | 由 MAF Agent 管理运行。一般对话用 `ChatClientAgent`，确有规划、技能或压缩需求时评估 `HarnessAgent` | 宿主显式开放允许的工具和数据源 |
| 保修、合同、采购等受约束任务 | MAF Workflows 主导步骤、条件分支、等待与恢复。模型节点只生成提案，工具节点受控执行 | 每个业务步骤至多一次外部动作。权限、费用预留、证据与审批由业务组件检查。领域验收器判定是否完成 |
| 出题、图片生成和跨任务协作 | MAF Workflows 负责流程图和汇总。按任务标识查询已发起的子任务 | 各节点只维护本领域的规则。恢复时不得重复发起已有的子任务或重放写入 |

**运行机制的保留条件。** 先用官方组件、配置和扩展点验证，记录候选版本、可复现输入、期望与实际行为。只有实验证明具体缺口后，才提出最小自研补充、对应测试和下次复评条件。验证受阻时标记待验证，暂停该路径切换。禁止把整个旧内核包装成一个执行器，或维护两套循环、重试和恢复入口。

**历史运行无需兼容。** 新版以空运行集合启动，不导入待审批、暂停、未核对或已完成的旧运行，不建转换作业、兼容外观或双读路径。上线前必须查清旧系统中可能已生效的外部操作，避免同一业务请求重新下单。本设计不授权删除旧库或历史审计数据。新版自身仍须支持重启、暂停、取消、审批和结果核对。

### 1.1 与 MEAI 的交接

[Microsoft.Extensions.AI（MEAI）改造](microsoft-extensions-ai-migration.md)负责模型客户端、供应商协议与传输。文中引用的文件是基线定位点，实施时按 MEAI 合并后的实际签名校准。两项任务的阶段编号互相独立。

| 责任方 | 拥有的改动 | 交接时需要的证据 |
|---|---|---|
| MEAI | `IChatClient`、消息和选项、供应商 HTTP、认证、重试、响应解析及底层遥测 | 结构化输出、取消、请求号、发送状态、用量缺失及错误的实际语义。用真实客户端和合成 HTTP 响应验证 |
| MAF | Agent、工具元数据、上下文提供程序、执行器、条件边、等待和恢复 | 受控模型节点不会隐式调用工具、跟随重定向或多次发送。用同一假传输统计底层请求 |
| 业务宿主 | 身份、可见证据、预算、审批、操作认领、独立验收和审计 | 重试、暂停、撤权和进程中断时，业务事实可核对，未确认结果不会触发重复写入 |

从已合并的 MEAI 提交建立独立实施工作树。先核对 [ChatModelGateway.cs](../src/MS.Microservice.AI.AgentHarness.Adapters/ChatModelGateway.cs)、[AIChatQuestionModelClient.cs](../src/MS.Microservice.AI.QuestionGeneration/AIChat/AIChatQuestionModelClient.cs)、[PlanGeneratorClient.cs](../../samples/AI/MS.Microservice.Samples.EducationalImages/PlanGeneratorClient.cs) 的最终版本。与 MEAI 统一协调[中央包版本](../../Directory.Packages.props)和宿主注册。不要在两个分支各自改写供应商、模型客户端或共享测试。若仍无法区分确定未发送与发送结果未知，暂停依赖这一事实的路径切换。

### 1.2 项目与依赖方向

候选核对版本为 [Microsoft.Agents.AI](https://www.nuget.org/packages/Microsoft.Agents.AI/1.29.0)、[Microsoft.Agents.AI.Workflows](https://www.nuget.org/packages/Microsoft.Agents.AI.Workflows/1.29.0) 和 [Microsoft.Agents.AI.Harness](https://www.nuget.org/packages/Microsoft.Agents.AI.Harness/1.29.0) 的 1.29.0。实施前按 MEAI 的最终依赖图验证版本、具体 .NET API 稳定性、传递包、发布体积及许可证。没有使用相应能力的项目不引入该包。

| 项目 | 改造职责 | 退出条件 |
|---|---|---|
| [AgentHarness.Abstractions](../src/MS.Microservice.AI.AgentHarness.Abstractions/) | 审查 `AgentContracts`、`RuntimeContracts`、`ModelContracts`、`ApprovalContracts`、`WriteContracts`、`Persistence` | 移除纯转发协议。保留可信身份、证据、审批、操作与验收契约，领域类型不暴露框架检查点 |
| [AgentHarness](../src/MS.Microservice.AI.AgentHarness/) | 用工作流替换通用调度。把业务条件从内核分部中拆出，分别测试 | 移除已由 MAF 接管的循环、状态转换、等待和重试。未通过的能力逐条记录 |
| [AgentHarness.Adapters](../src/MS.Microservice.AI.AgentHarness.Adapters/) | 接入已选定的模型客户端，实现提案读取、上下文投影和本地恢复验证 | 不重复封装供应商 HTTP，不在适配器内启动第二个 Agent 循环 |
| [PostgreSql](../src/MS.Microservice.AI.AgentHarness.PostgreSql/) 与 [DatabaseMigrator](../src/MS.Microservice.AI.AgentHarness.DatabaseMigrator/) | 存放工作流检查点及业务事实，显式迁移 | 通过空库迁移、竞争执行和故障恢复测试后，退出旧存储控制流 |
| [QuestionGeneration](../src/MS.Microservice.AI.QuestionGeneration/) 与 [样例宿主](../../samples/AI/) | 按需引用编排能力，领域工具和策略由各宿主提供 | 核心共享库不反向依赖样例。纯 MEAI 消费者无需安装 MAF |

<a id="capabilities"></a>

## 2. 通用能力逐项替换

以下各项区分框架提供的机制和项目负责的业务条件。框架提供某项 API 只证明可以验证这条路线，仍须用真实调用链确认行为。

| 原评估的替换点 | 计划采用的能力和改动位置 | 严格边界及验证 |
|---|---|---|
| 模型客户端、消息、选项 | MEAI 任务负责 `IChatClient`、`ChatMessage`、`ChatOptions` 与供应商协议。MAF 从 `ChatModelGateway` 上方接入 | 同一发送只计费一次。MAF 不增加另一套供应商客户端 |
| 结构化提案 | 在 `ModelProposal.cs`、`ChatModelGateway.cs` 验证 MAF 类型化输出和显式 Schema，替换重复格式生成、反序列化 | 测试缺字段、额外字段、空值组合及伪造证据。若绑定丢失字段存在性，先校验原始 JSON。格式降级另占额度 |
| 工具描述和参数绑定 | 在 `ToolContract.Json.cs`、`AgentDefinition.cs` 采用 MEAI 的 `AIFunction`、`AIFunctionFactory`，让 MAF 消费相同定义。外部工具按需使用 MCP | 先选保修查询工具，对照实际 Schema、未知参数和参数标准化。保留工具版本、业务意图、可见字段及资源授权。写工具不以可自动执行的委托暴露 |
| 会话和上下文 | 在 `ModelContext.cs`、`AgentRuntime.Context` 验证 `AgentSession` 和 `AIContextProvider` 注入经筛选的输入，替换重复拼装 | 每次重新授权。撤销历史证据访问后，后续消息、摘要、记忆和日志均不得重新带出原文。保留证据编号、版本和来源 |
| 运行与函数拦截 | 用 MAF 中间件统一 Agent 调用和由框架执行的函数调用的诊断、取消传递和通用检查 | 脚本、恢复和直接工具调用可能绕过中间件，最终权限与预算检查仍在副作用发生前执行，避免重复扣费 |
| 通用规划与循环 | 对普通助手对比 `ChatClientAgent` 和 `Microsoft.Agents.AI.Harness` 的 `HarnessAgent`，按需启用待办、记忆、压缩和技能 | 对受控任务检查文件记忆、网络搜索、技能、自动批准与自动调用均未隐式开放。不依赖实验性 `LoopAgent` 取代确定性验收 |
| 审批交互 | 简单函数确认可用 `ApprovalRequiredAIFunction`，跨步骤等待用 `RequestPort`，同一动作只走一种交互方式 | 两者都不能代替审批资格、绑定摘要、有效期与原子消费。480 元报价批准后即使只涨到 490 元且仍低于 500 元上限，也须重批 |
| 工作流与多 Agent | 优先采用类型化执行器和条件边。合同审核可另外验证独立条款并行检查、按版本汇总和冲突转人工 | 仅在实际需要时使用并行或移交。并行分支不共享可变上下文，不能以多个分支绕过总预算。现阶段不新建调度引擎 |
| 暂停、恢复与分布式执行 | 工作流进度优先交给 MAF 检查点，长时间跨服务调度再独立评估 Durable Extension | 比较宿主依赖、恢复故障和运维成本。保留操作认领、原操作查询、版本条件提交与可信回执。恢复位置不能证明外部已下单 |
| 追踪、日志和指标 | MAF OpenTelemetry 关联 Agent、模型和工具调用，复用 MEAI 的底层追踪，检查 [Diagnostics.cs](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/Diagnostics.cs) 和 `RunJournal.cs` 的职责 | 合成一次请求追踪耗时、工具次数和用量，验证无敏感正文、无重复统计。不采集追踪或遥测失败后，审批人、写入结果与证据仍可审计 |

**官方核对资料。** 模型与工具接入参照 [结构化输出](https://learn.microsoft.com/en-us/agent-framework/agents/structured-outputs)、[AIFunctionFactory](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.aifunctionfactory?view=net-11.0-pp) 和 [函数审批](https://learn.microsoft.com/en-us/agent-framework/agents/tools/tool-approval)。运行控制参照 [HarnessAgent 的能力及开关](https://learn.microsoft.com/en-us/agent-framework/concepts/harness)、[上下文提供程序](https://learn.microsoft.com/en-us/dotnet/api/microsoft.agents.ai.aicontextprovider?view=agent-framework-dotnet-latest)、[中间件](https://learn.microsoft.com/en-us/agent-framework/agents/middleware) 和 [Agent 循环的实验性说明](https://learn.microsoft.com/en-us/agent-framework/agents/looping)。持久化和诊断参照 [Durable Extension](https://learn.microsoft.com/en-us/agent-framework/hosting/durable-extension) 与 [OpenTelemetry](https://learn.microsoft.com/en-us/agent-framework/agents/observability/)。

**自动行为。** 受控模型节点优先验证 [UseProvidedChatClientAsIs](https://learn.microsoft.com/en-us/dotnet/api/microsoft.agents.ai.chatclientagentoptions.useprovidedchatclientasis?view=agent-framework-dotnet-latest)。它能阻止 `ChatClientAgent` 添加默认装饰器，无法关闭注入客户端已有的重试和工具循环。若仍然多发，记录失败样本，改验由 MAF 执行器直接调用 MEAI 单次模型接口，流程仍由 MAF 调度。受控场景只开启明确允许的能力，不隐式引入文件记忆、自动批准、Web 搜索或技能。

<a id="stages"></a>

## 3. 实施顺序与交付条件

| 阶段与模块 | MAF 拟接管 | 保留依据与验收场景 |
|---|---|---|
| 1 · AgentHarness 与 Adapters | 由 Workflows 驱动保修查询，模型提案和工具查询分别执行 | 对照原有业务轨迹。保留授权、提案校验、证据核对与费用预留。最后一次请求额度只允许一次物理发送 |
| 2 · QuestionGeneration | 将 QuestionGenerationHarness.RunAsync 的草拟、检查、审查、修复改为条件分支和回路 | 修复字段白名单、无进展判定、预算及 CommitAccepted 仍由业务校验。越权修复应拒绝，合格候选只提交一次 |
| 3 · 工具与人工审批 | 用 RequestPort 表达等待和恢复，串联采购报价、保存草稿与提交订单 | 保留审批人、摘要、版本和有效期校验。重复审批不发单。用采购示例验证工作流独立推进 |
| 4 · 持久化与恢复 | 验证 MAF 检查点能否恢复执行位置和待处理消息 | 核对 PostgresRunStore.TryCommitAsync 的版本控制和快照与事件原子提交。中断后按原操作标识核对结果，禁止重复写入 |
| 5 · 教育图片 | 用条件边串联分组、首图、引用编辑与独立生成 | 同组按行推进参考图，取消不补发。组间不共享状态 |
| 6～7 · 业务验收与清理 | 迁移通过验收的工作流，移除原有控制流和无引用类型 | 复测五类业务，记录维护责任、变更范围、依赖及故障恢复证据 |

**阶段依赖。** 第一阶段验证 MEAI 单次发送与只读 Agent 后，出题和教育图片可分别验证。采购在审批、写入和持久化三项均通过后才可切换。每个模块均须给出相同输入下的行为差异、后续维护工作、依赖增量和是否采用的结论。若收益只来自删除旧快照支持，单列该项，不归功于 MAF。

每阶段先固定合成输入和预期行为，完成候选路径与故障注入，再决定是否切换。旧实现通过基线提交留作离线对照，不在生产并发调用两条路径。以下文件均为已有实现的定位点，建议的节点和数据结构在实施中确定。

<a id="single-step"></a>

## 4. 阶段 1～2　通用 Agent 与出题

### 阶段 1　从保修查询验证框架能否独立推进

**执行路径。** 将 `AgentLoop.RunCoreAsync`、`AgentRuntime.DecideAsync` 和 `AgentKernel` 的通用推进逻辑改为 MAF 工作流的执行器和条件边。把必做步骤、脚本或模型选择、提案检查、工具调用、业务验收与停止拆为有明确输入和结果的步骤。将权限、预算和领域规则提取为可独立测试的业务组件。保修、合同、采购三个示例必须经过新入口，不能只替换内存循环。

主要入口为 [ReadOnlyAgent.cs](../src/MS.Microservice.AI.AgentHarness/ReadOnlyAgent.cs)、[AgentRuntime.cs](../src/MS.Microservice.AI.AgentHarness/AgentRuntime.cs) 和 [AgentWorkflowHost.cs](../src/MS.Microservice.AI.AgentHarness/AgentWorkflowHost.cs)。迁移时沿一条完整调用链检查 [工具定义](../src/MS.Microservice.AI.AgentHarness/AgentDefinition.cs)、[参数绑定](../src/MS.Microservice.AI.AgentHarness.Abstractions/ToolContract.Json.cs)、[上下文](../src/MS.Microservice.AI.AgentHarness/ModelContext.cs)、[提案解析](../src/MS.Microservice.AI.AgentHarness.Adapters/ModelProposal.cs) 和[预算结算](../src/MS.Microservice.AI.AgentHarness/AgentBudget.cs)。

以一条需要先查设备归属、再给出保修结论的请求验证控制权。工作流根据执行结果选择下一节点。业务组件返回准入、拒绝、等待、待核对或验收结果，不自行循环、调度下一节点或重试。

| 工作流推进 | 业务组件负责 | 可观察的验收结果 |
|---|---|---|
| 选择必做动作、脚本或模型提案 | 按身份及证据版本筛选输入，检查运行状态并按需预留费用 | 若走模型分支，本次只允许一次模型发送。模型提出查询后，不得在同一步自动执行查询 |
| 执行只读工具 | 重新授权并校验工具参数，限制可见字段 | 允许时只查一次。提案后撤权则零查询，旧上下文不得恢复已失效证据 |
| 检查结论，选择结束、补证或求助 | 验收器核对归属、设备和日期 | 缺证据时不能判定成功。需要再请求模型时必须单独申请下一步额度 |
| 暂停或恢复 | 核对运行版本、已消费的动作授权及发送事实 | 两个执行者竞争只能有一个获准推进。重放消息不能重复外部动作 |

**单步限制的验证方法。** MAF 的一轮工作流执行可能包含多个执行器。建议将一次外部动作的授权绑定到运行标识、业务步骤、动作类型和版本。外部调用前检查并原子认领。本步已经执行外部动作时，下一项动作必须等到下一步获得授权。整次运行的请求、工具或费用预算已经耗尽时，按对应停止原因结束，不得靠继续推进重置预算。分别核对模型、工具与下游记录，禁止把一个检查点、一轮执行或一次 Agent 调用直接计作一次发送。

**失败与结算。** 对要求持久化的任务，先保存动作认领，再发起调用。确定没有发送才释放相应预留。已确认发送则记录本次尝试，按可信用量结算。发送与否不明或已发送但用量缺失时保留待核对金额，不能把缺失值当作零消耗。若费用超过声明上限，记录实际发送并阻止超预算继续执行。调用方取消不等于外部没有收到请求。

**通过条件。** 在同一输入下对照旧版业务轨迹，覆盖提案、查询、撤权、取消、格式降级、暂停和重启。新路径不调用旧 `AgentKernel.RunAsync` 或 `AgentLoop.RunCoreAsync` 来驱动循环。对照仅在离线测试中进行。每条生产路径都只有一个运行入口。

**验收。** 在 [AgentHarness.Tests](../test/MS.Microservice.AI.AgentHarness.Tests/) 复跑 `ReadOnlyAgentTests`、`ModelBoundaryTests`、`ExecutionBoundaryTests`、`EvidenceAccessTests` 和 `ContextSelectionTests`。模型额度只剩一次时注入 429、断连和格式不支持，底层最多发送一次。撤权后零发送，未知用量不自动退款。只读流程拒绝写工具。

### 阶段 2　出题、审查与受限修复

**QuestionGeneration。** 用类型明确的执行器替换 [QuestionGenerationHarness.RunAsync](../src/MS.Microservice.AI.QuestionGeneration/Pipeline/QuestionGenerationHarness.cs) 的流程控制。草拟后先做本地校验，合格后审查。可修复的错误进入受限修复，随后重新校验。达到预算、未取得进展或发生不可修复错误时终止。仅传递当前候选、已核准的反馈和必要计数。[MAF 工作流构建与执行](https://learn.microsoft.com/en-us/agent-framework/workflows/workflows)

| 工作流边界 | 原有约束与迁移要求 |
|---|---|
| 预检 → 草拟 | `ValidatePreflight` 失败时不访问模型。系统指令与输入材料分离 |
| 候选 → 审查 | `ValidateCandidate`、`ValidateEvaluation` 分别校验候选和审查结果。审查建议不能直接授权修改 |
| 修复 → 复验 | `FindRepairScopeViolation` 检查字段白名单，`CreateProgressSignature` 判断有无进展。拒绝超范围修改 |
| 格式不支持 → 再尝试 | 保持 `CallWithFormatRetryAsync` 的能力判断与计数边界。MEAI 负责传输，禁止底层和工作流同时重试 |
| 通过 → 宿主提交 | 保留 `ExactQuestionDuplicateDetector` 和 `CommitAccepted`。工作流不得因恢复或重新读取结果而自动提交 |

**验收。** `QuestionGenerationHarnessTests` 和 `SystemTextJsonQuestionContractTests` 对照正常通过、越权修复、重复题、修复无进展、格式降级、取消等输入。逐次核对模型发送数和提交次数。失败候选零提交，通过的候选只提交一次。

<a id="recovery"></a>

## 5. 阶段 3～4　审批、外部操作与持久化

### 阶段 3　采购审批与结果核对

**AgentHarness。** 用 `RequestPort` 传递审批请求和回复。将 [AgentWorkflowHost.Approvals.cs](../src/MS.Microservice.AI.AgentHarness/AgentWorkflowHost.Approvals.cs) 中的身份、版本、摘要和有效期校验保留在可信宿主。[AgentWorkflowHost.Writes.cs](../src/MS.Microservice.AI.AgentHarness/AgentWorkflowHost.Writes.cs) 的写前认领与 [AgentWorkflowHost.Reconciliation.cs](../src/MS.Microservice.AI.AgentHarness/AgentWorkflowHost.Reconciliation.cs) 的原操作查询分别作为独立执行步骤。批准只改变授权状态，执行写入前再次核对权限。

下图给出目标路径。右侧供应商可能已接单，而工作流的最后一个检查点仍在写入前。恢复节点必须用原操作标识核对结果。

```mermaid
sequenceDiagram
    participant W as MAF 工作流
    participant B as 业务组件
    participant S as 业务存储
    participant P as 供应商
    W->>B: 提交审批回复
    B->>S: 校验并记录审批
    B-->>W: 返回审批状态
    W->>B: 下一步申请写入
    B->>S: 复核权限与版本，原子消费批准并认领操作
    alt 报价变化或授权失效
        S-->>B: 拒绝认领
        B-->>W: 重新审批或终止
    else 成功认领
        S-->>B: 已保存操作标识和冻结请求
        B->>P: 使用原操作标识下单
        alt 收到匹配的回执
            P-->>B: 返回匹配的订单回执
            B->>S: 保存回执与审计事件
            B-->>W: 返回已确认结果
        else 回执丢失或进程中断
            W->>B: 恢复后请求核对
            B->>S: 读取原操作并核对查单权限
            B->>P: 按原操作标识查询
            P-->>B: 查询结果或未知
            B->>S: 保存核对结果
            B-->>W: 确认完成或保持待核对
        end
    end
```

| 故障时刻 | 恢复行为 | 禁止发生 |
|---|---|---|
| 已批准，尚未认领 | 重新读取目标，复核身份、价格、版本、批准期限与摘要 | 将审批回复直接当作下单指令 |
| 已认领，发送状态不明 | 根据原执行归属及核对权限处理未决操作。没有可信证据时进入人工核对 | 释放原批准后生成新操作键重发 |
| 供应商已接单，本地回执未提交 | 查询原操作，核验匹配的订单与批准。检查员只核对被授权的订单 | 检查员替代原采购人继续下单 |
| 业务已提交，工作流检查点落后 | 读取已确认事实，复用结果继续后续步骤 | 重新发单、重复结算、覆盖批准时的成交价 |

**验收。** 用 `ApprovalTests`、`SafeWriteTests`、`ClaimFailureTests`、`WriteRecoveryTests` 和 `ProcurementTests` 注入重复批准、过期批准、参数变化、竞争认领和回执丢失。断言同一操作在受控测试中最多产生一次外部效果，未确认写入不能作为已成功结果交给模型。如果供应商缺少幂等键或可靠查询能力，只能保证本地不盲目重发，不能承诺下游恰好执行一次。持久化验收通过前，带写入的路径只做隔离测试。

### 阶段 4　只支持新结构的运行恢复

MAF 可以等待外部输入，并在一轮执行完成后记录工作流状态。业务系统是否已接单仍需要独立证据。验收应分别注入审批后未发送、发送后丢回执、收到回执后未保存三个中断点。[人工交互](https://learn.microsoft.com/en-us/agent-framework/workflows/human-in-the-loop) · [检查点与恢复](https://learn.microsoft.com/en-us/agent-framework/tutorials/workflows/checkpointing-and-resuming)

| 状态 | 建议由谁维护 | 恢复时的判断 |
|---|---|---|
| 执行位置、待处理消息、执行器局部数据 | MAF 检查点 | 以工作流定义版本和当前有效检查点恢复执行位置 |
| 运行版本、暂停或取消、审批结果、操作认领、回执 | 业务存储 | 恢复前验证版本、权限和操作状态。已确认的操作不得重发 |
| 请求额度、已预留费用、已结算费用 | 业务账本 | 按原发送证据结算。重放同一事件不能重复扣费或退款 |
| 审计记录 | 业务存储 | 关键状态与对应事件同步提交。框架事件仅作为可观测性补充 |

**AgentHarness.PostgreSql、DatabaseMigrator 与 Adapters。** 用 `CheckpointManager` 验证 .NET 端存取，优先复用框架定义的状态格式。新表和索引通过 [AgentDatabaseMigrator.cs](../src/MS.Microservice.AI.AgentHarness.PostgreSql/AgentDatabaseMigrator.cs) 显式建立。对照 [PostgresRunStore.TryCommitAsync](../src/MS.Microservice.AI.AgentHarness.PostgreSql/PostgresRunStore.cs)、[RunJournal.cs](../src/MS.Microservice.AI.AgentHarness/RunJournal.cs) 和 [LocalRunStore.cs](../src/MS.Microservice.AI.AgentHarness.Adapters/LocalRunStore.cs)，只保留框架未覆盖的原子性、并发控制和故障处理。若检查点与业务提交不能共享事务，先保存不可变检查点，再以版本条件原子提交有效引用和业务事件。恢复只认已提交引用。孤立检查点不得推进业务。该顺序仍需故障测试验证。[.NET 检查点与恢复](https://learn.microsoft.com/en-us/agent-framework/tutorials/workflows/checkpointing-and-resuming)

**写入前的事务独立完成。** 检查点与业务版本的关联只决定从哪里继续。外部调用之前仍要先提交操作认领、冻结请求和批准消费，不能等本轮检查点完成后才保存写入意图。恢复时先检查是否存在未决操作，再决定允许执行的节点。定义版本不匹配时停止自动推进并保留诊断信息。

**验收。** 专用 PostgreSQL 空库连续迁移两次，禁止启动时建表。以新结构创建等待审批、暂停、取消、认领未完成和已完成的运行。通过 `RecoveryTests`、`RunControlTests` 和 `InFlightControlTests` 验证进程重启、并发恢复与提交中断。两个执行者竞争时只能有一个推进版本。数据库测试被跳过时本阶段未通过。

<a id="scenarios"></a>

## 6. 阶段 5～6　教育图片与五类业务验收

### 阶段 5　教育图片批处理

**独立迁移单元。** 在 `samples/AI/MS.Microservice.Samples.EducationalImages` 中，以 [SentenceImageBatchOrchestrator.cs](../../samples/AI/MS.Microservice.Samples.EducationalImages/SentenceImageBatchOrchestrator.cs) 的 `GenerateBatchAsync` 为主要替换点。保留 `SceneGroupingAgent` 的场景识别、`SentenceEditDeltaAgent` 的差异提取、`SentenceImageReferenceEditPolicy` 的判定和 `ImageGenerationOrchestrator` 的实际生成及编辑能力。`PlanGeneratorClient` 与底层模型和媒体客户端不在本模块改造范围。

**建议流程。** 将场景分组结果作为输入。每组按 `RowIds` 依次执行，组间清空参考地址。不可编辑的组逐行独立生成。可编辑的组先生成首图，将有效地址存入该组的执行状态。后续行根据差异、可信度和可用地址选择编辑或独立生成。成功编辑且获得新地址时才推进参考图。按原行标识关联结果，保留是否编辑、是否复用、参考地址和置信度。

下表假设第三行满足编辑条件。核对第三行传入的实际参考地址，避免只检查第二行是否生成了图片。既有规则见[句子图片参考编辑设计](sentence-image-reference-edit-delta-design.md)。

| 三行场景 | 第 1 行 | 第 2 行 | 第 3 行应使用的参考图 |
|---|---|---|---|
| 编辑成功 | 生成 A | 以 A 编辑出 B | B |
| 差异不足或编辑不可用 | 生成 A | 独立生成 C | A，不能被 C 覆盖 |
| 返回原图或编辑结果无新地址 | 生成 A | 未产生可用新地址 | A |
| 首图没有可用地址 | 无地址 | 独立生成 | 独立生成，不跨组借图 |

**验收。** 复用 [SentenceImageBatchOrchestratorTests.cs](../../test/MS.Microservice.Samples.EducationalImages.Tests/SentenceImageBatchOrchestratorTests.cs)。补充上述三行用例、两组间的隔离及取消测试。记录每行实际生成和编辑次数、传入的参考地址与结果顺序。只在原策略允许时回退，取消或其他异常不触发额外生成。用新增一种编辑策略作为变更演练，比较修改范围、回归成本和失败定位难度。

### 阶段 6　按业务场景独立评审

| 场景与文件 | 候选替换点 | 保留规则和验收证据 |
|---|---|---|
| 保修 [WarrantyDemo](../../samples/AI/MS.Microservice.Samples.Warranty/WarrantyDemo.cs) | 将启动、按证据选查询、验证和回放接至只读工作流 | `WarrantyTests` 改变设备、归属和日期，结论应随证据变化。信息缺失时指出具体缺项，越权查询零执行 |
| 合同 [ContractDemo](../../samples/AI/MS.Microservice.Samples.Contracts/ContractDemo.cs) | 用查询和修订执行器驱动条款核实，把冲突送往人工复核 | `ContractReviewTests` 验证签署版本由宿主绑定。顺序变化不改变有效条款，引用缺失或冲突不得给确定结论，私有字段不得进入模型输入 |
| 采购 [ProcurementDemo](../../samples/AI/MS.Microservice.Samples.Procurement/ProcurementDemo.cs) | 将报价、存草稿、待审批、提交、查单和结案连接为工作流 | `ProcurementTests` 调整未超预算的报价也要重新审批。撤权后零提交，草稿和订单分别注入回执丢失，原操作只能核对，检查员不能继续下单 |
| 出题 [QuestionGenerationHarness](../src/MS.Microservice.AI.QuestionGeneration/Pipeline/QuestionGenerationHarness.cs) | 将审查和修复变为条件回路，删除重复调度 | `QuestionGenerationHarnessTests` 固定同一组模型响应，核对修复字段、尝试次数、停止原因和去重结果。最终提交由宿主触发 |
| 教育图片 [批处理入口](../../samples/AI/MS.Microservice.Samples.EducationalImages/SentenceImageBatchOrchestrator.cs) | 将分组、首图、编辑、独立生成变为条件分支 | 固定三行输入，记录真实的参考图演进。单行回退不污染下一行，两个组互不引用，取消不补发 |

<a id="acceptance"></a>

## 7. 阶段 7　质量评审、清理与切换

### 7.1 对照验证

以同一 MEAI 版本、配置、输入、故障脚本和初始业务状态比较原路径和候选路径。第一轮用受控 HTTP 传输与可计数的业务工具，既记录调用方的可见结果，也记录实际发送、执行归属、预留与结算、审批消费、恢复进度和外部效果。不得复制真实用户请求做双发对照。

| 评估维度 | 对照实验 | 决策依据 |
|---|---|---|
| 变更范围 | 新增一个保修查询工具，再为合同增加一条审核分支 | 记录改动项目、手写协议、需修改的共享内核及新增测试。普通扩展应尽量只改领域定义和流程注册 |
| 质量与可诊断性 | 模型格式不支持、网络错误、第三次成功。再模拟审批后丢失回执 | 前者应为一次逻辑决策、三步、三次实际发送。后者只查原操作。验证追踪能定位失败，关闭追踪仍可重建业务事实 |
| 升级和供应链 | 固定 .NET 与包版本，在隔离环境演练一次兼容升级 | 核对破坏性 API、实验标记、依赖增量、受影响模块和回归成本。不能仅凭发布方推定质量更高 |
| 运维成本 | 同负载比较延迟、内存、请求数、故障恢复耗时、额外服务与部署步骤 | 记录可复现的差异及业务影响。引入持久化服务须说明节省了哪些现有值守和修复工作 |

建议固定 SDK、主机、并发数、请求数和样本长度，比较 P50/P95 延迟（毫秒）、峰值内存（MiB）、物理发送次数及恢复耗时（毫秒）。实施前约定可接受的退化范围。记录维护变更需要触碰的项目和修改的公共 API，区分源码、二进制和行为兼容性。放弃历史运行兼容不代表其他公共契约可静默变更。

### 7.2 实施阶段的检查入口

以下命令供后续实施时在仓库根目录执行。每条成功后再运行下一条。使用 `--no-build` 前确认输入、依赖、目标框架和 Release 产物一致。使用合成凭据，专用 PostgreSQL 环境按[数据库恢复说明](../README.md)准备，测试连接只指向隔离库。

```powershell
$ai = 'MS.Microservice.AI/MS.Microservice.AI.slnx'
dotnet restore $ai --configfile nuget.config
dotnet build $ai -c Release --no-restore
./build/test-agent-harness-postgres.ps1
dotnet test $ai -c Release --no-build --logger trx --results-directory artifacts/maf/ai
dotnet test test/MS.Microservice.Samples.AgentHarness.Tests -c Release
dotnet test test/MS.Microservice.Samples.EducationalImages.Tests -c Release
dotnet test test/MS.Microservice.Architecture.Tests -c Release
```

先在专用库执行[恢复脚本](../../build/test-agent-harness-postgres.ps1)完成显式迁移并验证恢复，再用同一专用库核对全量结果。常规测试跳过数据库用例时，必须另附真实执行的恢复报告。验收资产包括 [AgentHarness 测试](../test/MS.Microservice.AI.AgentHarness.Tests/)、[PostgreSQL 测试](../test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests/)、[出题测试](../test/MS.Microservice.AI.QuestionGeneration.Tests/) 和[业务示例测试](../../test/MS.Microservice.Samples.AgentHarness.Tests/)。按阶段、提交和运行次数隔离报告。

### 7.3 采用与退出条件

**采用标准。** 优先选择让团队少维护通用协议、调度机制和框架扩展点的方案。即使总代码行数增加，只要业务约束通过验收且持续维护责任实质减少，仍可采用。反之，仅增加一层包装、保留全套旧逻辑的方案不应推广。

**清理及决策。** 逐项核对 `AgentKernel` 及其分部、`AgentLoop`、`AgentRuntime`、`LoopState`、`ProgressTracker` 和 `RunState`。业务规则移至独立组件后，删除已替代的调度、注册和格式转换。验收时从宿主追踪至实际外部调用，确认唯一的流程驱动方。每个模块列明由微软维护的部分、团队保留的规则、版本依赖、故障测试和变更演练结果。

**停止条件。** 出现隐式多发、越权、重复写入或恢复后错误推进时，阻止该模块切换。其他模块独立评估。只有通过业务验收且确实移除了重复运行机制，才将对应职责标记为已替换。

每条结论须给出基线与候选提交、依赖版本、场景、预期、实测、异常、发送次数、业务效果、脱敏报告路径及剩余风险。结论分为已替换、保留最小自研机制、验证未通过、验证受阻。后两种均不可宣称完成切换。

# 附录　代码规模与估算边界

<a id="size"></a>

## 附录　代码规模与估算边界

以下区间基于首版调度方案，仅供评估改动范围。新增的上下文、工具、遥测和升级演练未纳入这些区间，不能据此预测完整迁移收益或决定是否采用 MAF。

按 `4a3cfdb` 中下列入口文件逐行统计，排除空行和以 `//` 开头的行，保留括号。基线为源码行数实测值，删减与新增均是设计估算。净减少区间取最少删除减最多新增、最多删除减最少新增。负数表示代码增加。只估算列出的改造单元，未把整份文件视为可删除代码。

| 单元 | 基线行数 | 预计删除 | 预计新增 | 预计净减少 |
|---|---:|---:|---:|---:|
| 通用决策与调用 | 585 | 120～200 | 130～210 | −90～70 |
| 审批、写入与查单 | 521 | 45～85 | 70～120 | −75～15 |
| 运行状态与存储 | 500 | 90～160 | 130～210 | −120～30 |
| 保修示例 | 107 | 10～20 | 10～25 | −15～10 |
| 合同示例 | 82 | 8～18 | 10～25 | −17～8 |
| 采购示例 | 135 | 20～40 | 20～45 | −25～20 |
| 出题工作流 | 590 | 120～190 | 100～160 | −40～90 |
| 教育图片批处理 | 207 | 65～105 | 65～115 | −50～40 |

通用部分依次统计 `AgentLoop`、`AgentRuntime`、`LoopState`、`ChatModelGateway` 四个文件，`AgentKernel` 的 `Approvals`、`Writes`、`Reconciliation` 三个分部，以及 `RunState`、`RunJournal`、`PostgresRunStore`、`LocalRunStore` 四个文件。保修、合同、采购三个示例入口、出题和图片分别只算各自的入口文件。示例不重复计算共享内核。

估算依据是可替换的调度范围。例如出题 `RunAsync` 位于第 28～266 行，输入校验、预算、记录和提交仍有业务含义。删除区间只计预期可移出的控制流，新增区间计执行器、条件边、状态和注册。三份示例只有较短的宿主调度，采购和存储还需要独立的授权和一致性检查。未经原型验证，不承诺净减量。
