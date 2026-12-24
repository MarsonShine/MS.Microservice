# MS.Microservice.AI

这个目录是完整的 AI 模块：通用契约、运行策略、Provider 适配、QuestionGeneration、测试和设计说明集中在一起。

| 项目 | 用途 |
|---|---|
| AI.Abstractions | 请求、响应、能力和调用接口；业务按能力依赖它 |
| AI.AgentHarness.Abstractions / AI.AgentHarness | [只读 Agent 循环](#只读-agent-循环)、可恢复运行、写入和审批的契约与实现 |
| AI.AgentHarness.Adapters | 将已有聊天提供商接入 Agent，逐次校验模型提案和用量 |
| AI.AgentHarness.PostgreSql / AI.AgentHarness.DatabaseMigrator | [保存和恢复运行](#保存和恢复运行)，显式创建数据库对象 |
| AI.Core | 配置解析、路由、限流/熔断/报告管线和公共传输逻辑 |
| AI.OpenAI / Azure / DeepSeek / Qwen | 各 Provider 的端点、能力差异与数据映射 |
| AI.QuestionGeneration | 可单独使用的题目生成 Harness，不属于教育图像场景 |

打开 [MS.Microservice.AI.slnx](MS.Microservice.AI.slnx) 即可集中开发这个模块。
在本目录执行 dotnet build MS.Microservice.AI.slnx -c Release，或 dotnet test MS.Microservice.AI.slnx -c Release。

先看[设计思路](docs/design.md)，再看 [AI.Core](src/MS.Microservice.AI.Core/README.md)。
教育图像的编排和 Qwen 场景适配位于 samples/AI，不是这个模块的默认依赖。
以下保留详细配置与能力说明。

## 保存和恢复运行

第一次接入时，可以先跑[客服、采购和合同审核示例](../docs/agent-harness-v1/getting-started.md)，比较不同证据下的决策、审批和中断恢复。示例默认离线运行。[迁移验收记录](../docs/validation/T-20261224-MAF/summary.md)列出版本、测试和性能边界。

MAF Workflows 1.29.0 负责选择下一步。MEAI 11.0.1 提供消息、响应格式和提案 Schema。原 AgentLoop 和 AgentKernel 入口已删除。只读任务使用 ReadOnlyAgent，需要审批或持久化时使用 AgentWorkflowHost。示例的 Workflow 属性取代 Kernel。旧调用方需更新源码并重新编译。自定义 IRunStore 实现需要按版本保存 StoredRun 的 WorkflowVersion 和 Checkpoint。

采购命令行示例单独设置 `TieredPGO=false`。默认运行时配置下采购峰值工作集超出了本次验收上限。长驻服务请按部署负载独立验证，详见[切换评审](../docs/validation/T-20261224-MAF/adoption.md)。

部署时只在迁移进程的环境中设置 `AGENT_HARNESS_POSTGRES`，使用有建表权限的连接。从本目录执行下列命令。迁移可重复执行，应用启动不会改动数据库结构。

```powershell
dotnet run --project src/MS.Microservice.AI.AgentHarness.DatabaseMigrator -c Release -- migrate
```

切换到 MAF 前先停止旧执行者，核对仍在途的订单、审批和费用。禁止新旧宿主共同写入同一存储。显式迁移会增加 `workflow_version` 和 `checkpoint` 两列，保留旧记录及请求键，不导入历史运行。本地文件采用相同约束。工作流版本缺失或不符时，读取运行会抛出 `InvalidDataException`。请保留原始记录供核对，切勿补写版本、清空请求键或改用新键重发未确认订单。

等待审批时，MAF 检查点随快照和事件一起提交。暂停保留待回复请求，决定或取消后清除。普通单步执行结束时没有待回复消息，后续从最近提交的业务状态启动。进程中断后先检查执行归属和原操作回执，不能把检查点当作下单成功或失败的凭据。

宿主提供 `NpgsqlDataSource`、`PostgresRunStore`、已认证的 `AgentIdentity` 和 `AgentDefinition`，用它们创建 [AgentWorkflowHost](src/MS.Microservice.AI.AgentHarness/AgentWorkflowHost.cs)。应用账号需要读取和更新运行表、插入新运行及读写追加日志的权限。禁止业务调用方直连存储。快照包含目标、观察结果和冻结的写入请求，需限制数据库和备份的访问范围。按版本加载的输入只保存引用，原文由宿主管理。终态快照默认保留 30 天，使用迁移命令的 `purge-expired` 参数清除过期内容，保留请求键与审计摘要。离线示例可以用 `LocalRunStore`，仅限单机、受限目录和模拟数据，文件需由宿主管理清理。

1. 用 `StartAsync(requestId, goal, inputVersion)` 启动。同一请求键只对应一份输入。需要核对原件时配置 `LoadInput`，使用 `StartWithInputAsync` 绑定版本和内容标识。提示词、策略、脚本或验收器变化时必须更新领域版本。路由、工具版本或预算不兼容时，恢复会返回 `Incompatible`，请使用原配置处理。
2. 传回最新快照的 `Version` 调用 `StepAsync` 或 `RunAsync`。前者最多调用一次模型或工具，也可能只改变状态。后者连续推进到等待、暂停、冲突或终态。遇到冲突先检查返回的快照。调用会改变运行状态的入口前，先结束外层事务。模型和工具在数据库事务外执行。
3. 普通暂停使用 `PauseAsync` 和 `ResumeAsync`。业务放弃使用 `CancelAsync`。宿主退出时取消本地令牌。确认旧执行者已退出后，用 `RecoverAsync` 传入原版本和执行标识，保留已预留的额度。不要按超时自动抢占。
4. `GetAsync` 查看状态，`ReplayAsync` 读取本次运行的观察和事件。回放不触发外调。另一次业务请求需要单独授权。未核实的写入须按原键查证，不能换键重跑。

### 验证数据库恢复

准备一个可丢弃的 PostgreSQL 空库，只把测试连接放进环境变量 `AGENT_HARNESS_TEST_POSTGRES`。测试会写入故障数据、清理过期快照，并让子进程强制退出。请勿使用业务库。安装 .NET 11 SDK 后，在当前目录运行以下命令。

```powershell
dotnet build MS.Microservice.AI.slnx -c Release
pwsh -NoProfile -File ../build/test-agent-harness-postgres.ps1
```

[验收脚本](../build/test-agent-harness-postgres.ps1)临时将 `AGENT_HARNESS_POSTGRES` 指向该测试库，显式迁移两次，再用同一库运行 Release 测试。它只读取本轮生成的 TRX，核对每个必测场景和全部结果。缺少连接、迁移失败、未发现测试、跳过、失败或缺少结果都会使检查失败。新增关键场景时同步更新脚本中的用例名。

直接执行 `dotnet test` 时，缺少连接会跳过数据库测试。[CI](../.github/workflows/dotnet-ci.yml) 为上述脚本单独启动 PostgreSQL 16，使用临时凭据和本机动态端口。结果位于仓库根目录下的 `artifacts/agent-harness-postgres/`，工作流按 `agent-harness-postgres` 单独归档。

## 安全写入和结果核对

宿主将 [IWriteHandler](src/MS.Microservice.AI.AgentHarness.Abstractions/WriteContracts.cs) 和 `WritePolicy` 注册为 `SafeWriteTool`。只给确实支持按键去重、核对内容和结果的下游使用这类工具。`Prepare` 依据已有事实构造意图、目标、版本、载荷和预览。同一运行里，意图相同且内容相同的申请不会再发，意图相同却换了内容会以 `IntentConflict` 停止。两笔独立业务必须提供不同的意图。

写入先保存请求，再登记发送尝试。处理器应把 `OperationId` 和冻结的请求传给下游。返回回执前要验证外部记录确实属于这个目标、版本和内容。只回显请求摘要无法证明外部操作已经发生。核实成功的结果进入 `AgentContext.Writes`，领域验收器还要判断证据是否足以完成任务。

- 遇到 `WaitingExternal` 时，按 `CheckAfter` 唤醒。遇到 `NeedsReconciliation` 时，用原版本和操作标识调用 `ReconcileAsync`。每次只查询一次，查不到记录时返回 `Unknown`。仅当下游能排除稍后提交才可返回 `NotApplied`，之后仍需重新检查幂等窗口、授权和预算。
- 结果未明时，取消只能冻结新动作。若次数或期限用尽，应由授权人员核实业务凭据，再通过 `ResolveAsync` 给出结果和凭据引用。人工确认未生效会终止原请求，不能直接重发。

若发起人已失去运行权限，改由独立身份查证。仅当写入或查证仍被原执行者占用时，才需要 `IWriteRecoveryAccess` 和可信的退出记录。详见[发起人离职后的核对和接管](../docs/agent-harness-v1/getting-started.md#订单已生效采购人已离职)。

参见[丢失回执、取消和人工核实](test/MS.Microservice.AI.AgentHarness.Tests/SafeWriteTests.cs)及[进程退出测试](test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests/WriteRecoveryTests.cs)。

## 高风险写入和审批

用 `ApprovalTool` 注册必须经人工决定的工具。宿主从当前登录状态取得审批人身份。审批页先调用 `GetApprovalAsync`，展示 `Request.Plan.Preview`、目标、版本、参数和到期时间，再将读到的 `ApprovalPreview` 原样交给 `DecideAsync`。审批入口不会提交业务请求。拒绝会终止原动作，普通恢复无法代替批准。到期时宿主可调用 `StepAsync` 记录过期结果。

批准后将返回的版本传给 `RunAsync`。内核重新判断审批人资格和执行权限，通过 `IApprovalGate.CheckTargetAsync` 单独核对当前目标。返回 `Changed` 后，旧审批失效，领域应查询最新资料并为新版本提出新的意图。返回 `Blocked` 会直接停止。复核和提交各计一次工具调用。

目标可能在复核后再次变化。下游必须把版本比较和实际写入放在同一事务内。版本不符、确认没有写入且可以重新申请时，返回 `WriteOutcome.TargetChanged`。内核在登记发送意图时消费批准，进程退出后只允许核对结果。即使能够证明没有写入，也不能继续使用原批准。见[审批契约测试](test/MS.Microservice.AI.AgentHarness.Tests/ApprovalTests.cs)。

## 只读 Agent 循环

从本目录执行以下命令，查看[库存查询示例](test/MS.Microservice.AI.AgentHarness.Tests/ReadOnlyAgentTests.cs)如何根据查询结果决定下一步。

```powershell
dotnet test test/MS.Microservice.AI.AgentHarness.Tests/MS.Microservice.AI.AgentHarness.Tests.csproj -c Release
```

向 [ReadOnlyAgent](src/MS.Microservice.AI.AgentHarness/ReadOnlyAgent.cs) 提供决策源、只读工具、领域验收器和步数上限，再调用 `RunAsync(goal, cancellationToken)`。脚本的一次决策和一次查询各占一步。例如，提出查询、读取库存、提交答案共需三步。首次查询没有结果时，补查一次需要再预留两步。

候选答案引用本次运行中有内容的读取步骤。内核核实引用，领域验收器判断证据是否支持结论。调用方通过 `StopReason` 和 `Steps` 查看停止原因及过程，只有验收通过时 `Answer` 才有值。轨迹可能含业务数据，应按需查看。

要接入模型，请在宿主中用 `AgentDefinition` 注册授权策略、工具契约、验收器和预算。将已解析的聊天路由与匹配的提供商交给 [ChatModelGateway](src/MS.Microservice.AI.AgentHarness.Adapters/ChatModelGateway.cs)。领域指令来自宿主，目标、查询结果和纠错反馈一律放在用户消息里。宿主应限制工具的实际权限，确保查询处理器只能读取数据。在 `ToolContract.ModelValue` 中明确选出可发给模型的字段。未声明或转换失败会阻止发送。

领域可以用 `requiredStep` 根据现有事实提出必做动作，返回空值时再让脚本或模型选择。必做动作同样需要授权，每次决策都要记账。只读查询可以设置单次超时，超时重试前会重新检查工具、步数与截止时间。验收器发现证据互相冲突时可以用 `GoalVerdict.NeedsHelp` 转交人工核实。

一次逻辑决策可能发送多次请求。适配器将提供商的重试次数设为零，内核逐次预留请求额度。宿主也要关闭传输层的自动重发和重定向。设置费用上限时，请用 `ModelPricing` 给出可信的单次费用上界和输入输出单价。调用后缺少响应依据时，保留请求额度和费用预留。收到可信的超价回执时，内核记录实际费用，以 `ModelUsageInvalid` 停止。详见[用量和审计](../docs/agent-harness-v1/getting-started.md#读懂用量和审计)。可用[受控传输测试](test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)核对请求和消息内容。阶段边界见[设计与实现计划](../docs/agent-harness-v1/README.md)。

---
教育图像场景已迁至 samples/AI/MS.Microservice.Samples.EducationalImages。使用该场景时引用场景类库，调用 services.AddImagePromptPipeline()；Qwen 参考图适配还需 services.AddQwenEducationalImages()。通用 AddQwen() 不注册场景适配器。

## MS.Microservice.AI

Independent AI module family for MS.Microservice. It provides provider-neutral Chat, structured JSON output, TTS, ASR, image generation, image edit, educational image prompt planning, and a bounded question-generation Harness with providers for OpenAI, Azure, DeepSeek, and Qwen.

### Packages

| Package | Purpose |
|---|---|
| `MS.Microservice.AI.Abstractions` | Chat routing options and provider contracts built on `Microsoft.Extensions.AI.Abstractions`, plus `IAITtsClient`, `IAIAsrClient`, `IAIImageGenerationClient`, `IAIImageEditClient`, request/response DTOs, and unified exceptions. |
| `MS.Microservice.AI.Core` | Options, model resolution, routing, DI, shared execution policies, and HTTP adapters for media endpoints. |
| `MS.Microservice.AI.QuestionGeneration` | Business-neutral question contracts and a bounded Draft → Validate → Review → Repair Harness, strict JSON Schema integration, Attempt auditing, budgets, repair allowlists, and pluggable question definitions. |
| `MS.Microservice.AI.OpenAI` | Chat Completions through the official OpenAI .NET SDK and Microsoft.Extensions.AI.OpenAI, plus TTS, ASR, image generation, and image editing. |
| `MS.Microservice.AI.Azure` | Azure Chat Completions and Responses through the official OpenAI .NET SDK and Microsoft.Extensions.AI.OpenAI, Azure AI Speech synthesis, Azure OpenAI audio, and GPT Image generation and editing. Supports `AzureCloud` mappings. See the [Azure setup guide](docs/azure.md) and [configuration reference](docs/azure-configuration.md). |
| `MS.Microservice.AI.DeepSeek` | Chat Completions over DeepSeek's OpenAI-compatible API using the official OpenAI .NET SDK and Microsoft.Extensions.AI.OpenAI. Chat only. |
| `MS.Microservice.AI.Qwen` | Chat Completions through the official OpenAI .NET SDK and MEAI at the DashScope compatible-mode endpoint. Also provides TTS, ASR, image generation, image edit, and **reference-image edit** via `IQwenImageReferenceEditClient` at the multimodal endpoint. |

### Quick Start — Image Prompt Pipeline

```csharp
// Program.cs
builder.Services.AddMicroserviceAI(builder.Configuration)
    .AddOpenAI()
    .AddQwen()   // for reference-image editing
    .Services
    .AddImagePromptPipeline(); // Requires the samples/AI education scenario library

// Usage: one-step text → image
var orchestrator = provider.GetRequiredService<ImageGenerationOrchestrator>();
var result = await orchestrator.GenerateFromTextAsync("Be careful! Don't run in the classroom.");

// Usage: structured reference-image edit
var delta = member.EditDelta; // from SentenceEditDeltaAgent
var editResult = await orchestrator.GenerateFromReferenceEditDeltaAsync(delta, referenceImageUrl);

// Usage: batch sentence images (full flow)
var agent = provider.GetRequiredService<ISceneGroupingAgent>();
var grouping = await agent.GroupAsync(excelRows);

var deltaAgent = provider.GetRequiredService<SentenceEditDeltaAgent>();
foreach (var group in grouping.Groups) { await deltaAgent.EnrichAsync(group, excelRows); }

var batchOrchestrator = provider.GetRequiredService<SentenceImageBatchOrchestrator>();
var results = await batchOrchestrator.GenerateBatchAsync(excelRows);
```

> See `../samples/AI/MS.Microservice.Samples.EducationalImages/README.md` for full documentation on the image prompt pipeline, scene grouping, structured edit delta, anti-clutter design, and dual-prompt architecture.

### Quick Start — Question Generation Harness

```csharp
builder.Services.AddMicroserviceAI(builder.Configuration)
    .AddOpenAI();

builder.Services
    .AddQuestionGeneration(options =>
    {
        options.DraftScenario = "QuestionGenerationDraft";
        options.ReviewScenario = "QuestionGenerationReview";
        options.RepairScenario = "QuestionGenerationRepair";
    })
    .AddDefinition<MyQuestionDefinition>();

var harness = serviceProvider.GetRequiredService<IQuestionGenerationHarness>();
var result = await harness.GenerateAsync(contextSnapshot, blueprint, cancellationToken: cancellationToken);

if (result.Accepted)
{
    await repository.SaveAsync(result.Candidate!, cancellationToken);
    harness.CommitAccepted(result); // only after the host transaction commits
}
```

The framework contains no fixed educational question codes or database projection. Applications provide `QuestionCandidate`, `IQuestionDefinition`, `IQuestionBlueprintPlanner`, and versioned prompts. See [QuestionGeneration Code Guide](src/MS.Microservice.AI.QuestionGeneration/README.md) and [architecture deep dive](src/MS.Microservice.AI.QuestionGeneration/docs/ARCHITECTURE.md).

### Capability Matrix

| Provider | Chat | JSON Object | JSON Schema request | TTS | ASR | Image Generation | Image Edit | Reference Image Edit |
|---|---|---|---|---|---|---|---|---|
| OpenAI | Yes | Yes | Yes, model-dependent | Yes | Yes | Yes | Yes | No |
| Azure | Yes | Yes, model-dependent | Yes, model-dependent | Yes | Yes | Yes, GPT Image | Yes, GPT Image | No |
| DeepSeek | Yes | Yes, model-dependent | Sent on request, model-dependent | No | No | No | No | No |
| Qwen | Yes | Yes, model-dependent | Sent on request, model-dependent | Yes | Yes | Yes | Yes | Yes |

`ChatOptions.ResponseFormat` supports `ChatResponseFormat.Text`, `ChatResponseFormat.Json`, and `ChatResponseFormat.ForJsonSchema(schema, name)`. Structured formats are non-streaming only. A Provider must explicitly return `unsupported_response_format` before QuestionGeneration downgrades `JsonSchema → JsonObject → Text`. Authentication, rate-limit, timeout, safety, and unrelated request errors never trigger format fallback.

> **架构说明**：
> - `ChatCompletionsProviderBase` 管理聊天调用的并发与 HTTP 执行。四个 Provider 共用 `OpenAIChatCompletions`，媒体操作使用各自的协议实现。
> - 参考图编辑使用独立的 `IReferenceImageEditClient` (Samples.EducationalImages) → `IQwenImageReferenceEditClient` (Qwen) → `QwenReferenceImageEditAdapter`。
> - `AIImageEditRequest` 保持二进制编辑语义（inpainting / background removal），没有 `ReferenceImageUrl`。
> - `MS.Microservice.Core` 是允许依赖的核心层。

### Chat API migration

**Upgrade the AI packages together.** The first MEAI release line targets `1.0.0`. Applications built against the `0.1.0` chat contracts need source changes and a rebuild. The seven packages in this group share the `MS.Microservice.AI.` prefix. See the [version decision](../docs/decisions/0005-ai-chat-package-contracts.md) and [API changes](../docs/validation/T-20261224-MEAI-P5-API/summary.md#historical).

1. Save the previous application, configuration and resolved dependencies. Pin `Abstractions`, `Core`, the providers you use (`OpenAI`, `Azure`, `DeepSeek`, `Qwen`) and `QuestionGeneration` if installed to the same release. NuGet dependencies specify minimum versions. Check the resolved versions in the lock file or `project.assets.json`.
2. Update custom implementations and test doubles. `IAIModelResolver.ResolveChatModel` takes `AIChatOptions`. Both `IAIChatProvider` methods take the resolved model, an `IReadOnlyList<ChatMessage>`, `AIChatOptions` and a cancellation token. Return `ValueTask<ChatResponse>` from `GetResponseAsync` and `IAsyncEnumerable<ChatResponseUpdate>` from `GetStreamingResponseAsync`. Pass an `IChatClient` as the first argument when constructing `AIChatQuestionModelClient`.
3. Restore the full dependency graph, including the OpenAI SDK and Microsoft.Extensions.AI.OpenAI for the providers. Rebuild and deploy the application with those dependencies as one unit. The pre-SDK providers reference a removed internal Core type. Replacing Core alone causes a `TypeLoadException` when the affected chat type loads. Roll back the entire unit.

Register providers as before and resolve `Microsoft.Extensions.AI.IChatClient`. If the host already registered one, that registration wins. Use `AIChatOptions` for a trusted provider, scenario, timeout, local request ID or `Strict = false` with a named schema. Set `ModelId` when choosing a provider. A scenario without a matching model falls back to `Default`. A single plain text part per message is supported. Tools, files, unsupported options and arbitrary provider properties fail before sending.

Use `ChatResponse.ModelId`, `FinishReason?.Value` and nullable `Usage`. The response body ID is `ResponseId`. Read provider information from `AdditionalProperties` with `AIChatMetadata.Provider` and `AIChatMetadata.ProviderRequestId`. Read all updates from `GetStreamingResponseAsync` to receive trailing `UsageContent` and observe any late failure. Dispose the enumerator on early exit. Standard request sampling uses single precision. Configure the scenario for values requiring double precision.

Azure Responses uses the official `ResponsesClient` through MEAI. It sends the full input with `store: false` and `max_output_tokens` when configured. Streaming requires a terminal event. A bare `[DONE]` or a truncated stream raises `ResponseInvalid`. The pinned SDK marks the Responses API and its MEAI entry point as experimental (`OPENAI001`).

OpenAI and Azure Chat Completions use the official OpenAI .NET SDK through `AsIChatClient()` for both regular and streaming requests. Both accept text messages with `system`, `developer`, `user`, or `assistant` roles. Unknown roles fail before sending. The SDK sends `max_completion_tokens` when a limit is set, including on a custom `BaseAddress`. Check that the target endpoint accepts this field. For Azure deployments requiring `max_tokens`, set `MaxTokenParameter` in the [deployment configuration](docs/azure-configuration.md). Azure uses the selected resource key and deployment for the entire call, including retries. Plain text omits `response_format`. A refusal or a `content_filter` finish raises `AIContentSafetyException`. Text from the refused response or frame is withheld. See the [SDK acceptance report](../docs/validation/T-20261224-MEAI-SDK/summary.md).

DeepSeek uses the same SDK and MEAI adapter for regular and streaming chat. The default endpoint is `https://api.deepseek.com/chat/completions`. A custom `BaseAddress` retains its path prefix. Requests use Bearer authentication and `max_tokens`. An `aborted` or `insufficient_system_resource` finish raises a non-transient `AIProviderException` with code `ProviderUnavailable`. No partial text from that frame is returned. See [DeepSeek's API reference](https://api-docs.deepseek.com/api/create-chat-completion/).

Qwen chat uses `https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions` by default, with Bearer authentication and `max_tokens`. Custom base paths and headers are preserved. Streaming requests include usage. Count the last usage frame once. Chat content inspection failures raise `AIContentSafetyException`. A malformed schema or response format is an invalid request and does not trigger a format downgrade. See the [DashScope API reference](https://help.aliyun.com/zh/model-studio/qwen-api-via-openai-chat-completions).

`AddOpenAI()`, `AddAzure()`, `AddDeepSeek()` and `AddQwen()` disable automatic redirects on the default handler and leave timeouts to the configured model for chat and media. The SDK has no additional retry or network timeout. Configure the final service URL. A custom handler must also prevent automatic redirects and retries when each physical send counts against an Agent request budget. The [migration report](../docs/validation/T-20261224-MEAI/summary.md) lists the breaking API changes and the results of the offline protocol tests.

### Quick Start

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;

var configuration = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json")
    .AddEnvironmentVariables()
    .Build();

var services = new ServiceCollection();
services.AddMicroserviceAI(configuration)
    .AddOpenAI()
    .AddDeepSeek()
    .AddQwen();

using var provider = services.BuildServiceProvider();
var chatClient = provider.GetRequiredService<IChatClient>();
var ttsClient = provider.GetRequiredService<IAITtsClient>();
var asrClient = provider.GetRequiredService<IAIAsrClient>();
var imageClient = provider.GetRequiredService<IAIImageGenerationClient>();

var response = await chatClient.GetResponseAsync(
    [new ChatMessage(ChatRole.User, "Hello")],
    new AIChatOptions { Scenario = "Default" });

var speech = await ttsClient.SynthesizeAsync(new AITtsRequest
{
  Input = response.Text,
  Scenario = "Speech",
});

var transcription = await asrClient.RecognizeAsync(new AIAsrRequest
{
  Audio = new AIBinaryContent
  {
    Content = speech.Audio.Content,
    ContentType = speech.Audio.ContentType,
    FileName = speech.Audio.FileName,
  },
  Scenario = "Transcription",
});

var image = await imageClient.GenerateAsync(new AIImageGenerationRequest
{
  Prompt = transcription.Text,
  Scenario = "Poster",
});
```

### Configuration

```json
{
  "AI": {
    "DefaultProvider": "OpenAI",
    "Providers": {
      "OpenAI": {
        "ApiKeySecretName": "AI_OPENAI_API_KEY",
        "BaseAddress": "https://api.openai.com/v1/",
        "TimeoutSeconds": 100,
        "MaxRetryAttempts": 2,
        "ConcurrencyLimit": 8
      },
      "DeepSeek": {
        "ApiKeySecretName": "AI_DEEPSEEK_API_KEY",
        "BaseAddress": "https://api.deepseek.com/",
        "TimeoutSeconds": 80,
        "MaxRetryAttempts": 2,
        "ConcurrencyLimit": 4
      },
      "Qwen": {
        "ApiKeySecretName": "AI_QWEN_API_KEY",
        "BaseAddress": "https://dashscope.aliyuncs.com/compatible-mode/v1/",
        "TimeoutSeconds": 120,
        "MaxRetryAttempts": 2,
        "ConcurrencyLimit": 4
      }
    },
    "Models": {
      "Chat": {
        "Default": {
          "Provider": "OpenAI",
          "Model": "gpt-4.1-mini",
          "Temperature": 0.2
        },
        "Coding": {
          "Provider": "DeepSeek",
          "Model": "deepseek-v4-pro",
          "Temperature": 0.1,
          "TimeoutSeconds": 60
        },
        "ChineseAssistant": {
          "Provider": "Qwen",
          "Model": "qwen-plus",
          "Temperature": 0.3
        },
        "QuestionGenerationDraft": {
          "Provider": "OpenAI",
          "Model": "draft-model",
          "Temperature": 0.4,
          "MaxOutputTokens": 3000
        },
        "QuestionGenerationReview": {
          "Provider": "OpenAI",
          "Model": "review-model",
          "Temperature": 0,
          "MaxOutputTokens": 1800
        },
        "QuestionGenerationRepair": {
          "Provider": "OpenAI",
          "Model": "repair-model",
          "Temperature": 0.2,
          "MaxOutputTokens": 3000
        }
      },
      "Tts": {
        "Speech": {
          "Provider": "OpenAI",
          "Model": "gpt-4o-mini-tts",
          "Voice": "alloy",
          "ResponseFormat": "mp3",
          "TimeoutSeconds": 30
        }
      },
      "Asr": {
        "Transcription": {
          "Provider": "OpenAI",
          "Model": "whisper-1",
          "ResponseFormat": "verbose_json",
          "TimeoutSeconds": 60
        }
      },
      "ImageGeneration": {
        "Poster": {
          "Provider": "Qwen",
          "Model": "qwen-image",
          "Count": 1,
          "Size": "1024x1024",
          "ResponseFormat": "b64_json",
          "TimeoutSeconds": 90
        }
      },
      "ImageEdit": {
        "Cleanup": {
          "Provider": "OpenAI",
          "Model": "gpt-image-1",
          "Count": 1,
          "ResponseFormat": "url",
          "TimeoutSeconds": 90
        }
      }
    },
    "RateLimiting": {
      "Enabled": false,
      "RequestsPerWindow": 600,
      "WindowSeconds": 60
    },
    "CircuitBreaker": {
      "Enabled": false,
      "FailureThreshold": 5,
      "BreakDurationSeconds": 30
    },
    "PayloadLimits": {
      "MaxChatCharacters": 200000,
      "MaxStreamingChatCharacters": 200000,
      "MaxTextCharacters": 100000,
      "MaxAudioBytes": 26214400,
      "MaxImagePromptCharacters": 20000,
      "MaxImageBytes": 20971520,
      "MaxImageMaskBytes": 20971520
    }
  }
}
```

### Environment Variables

- `AI__PROVIDERS__OpenAI__ApiKey`
- `AI__PROVIDERS__DeepSeek__ApiKey`
- `AI__PROVIDERS__Qwen__ApiKey`
- `AI_OPENAI_API_KEY`, `AI_DEEPSEEK_API_KEY`, `AI_QWEN_API_KEY` when the corresponding `ApiKeySecretName` is configured
- `AI__Models__Tts__Speech__Voice`
- `AI__Models__ImageGeneration__Poster__ResponseFormat`

### 响应读取预算

在 `AI:Providers:<Provider>` 配置响应预算，内置 Provider 的聊天、语音和图像能力共同使用这些配置：

| 属性 | 默认值 | 约束 |
| --- | --- | --- |
| `MaxResponseBytes` | 64 MiB | 成功的非流式响应正文；1 到 `Int32.MaxValue` 字节 |
| `MaxErrorResponseBytes` | 64 KiB | HTTP 错误正文，也适用于 SSE 握手失败；1 到 `Int32.MaxValue` 字节 |
| `MaxStreamLineCharacters` | 1,048,576 | 成功 SSE 响应每行的 UTF-16 字符数，正整数；不计行尾 CR/LF |

字节预算以实际正文为准，不能通过省略或伪造 `Content-Length` 绕过。成功 SSE 响应保持流式，每一行（包括注释和其他被忽略的行）都先检查长度；支持 LF、CR、CRLF、BOM 与 EOF 末行，仍按现有单 `data:` 行协议解析。行预算不是整个 SSE 响应的总量上限，完整流仍受原有超时和调用方取消约束。

超限抛出 `AIProviderException`，错误码为 `ResponseInvalid`、`IsTransient` 为 `false`，不自动重试；保留 Provider、模型、场景、请求标识和 HTTP 状态等上下文。它限制收到正文后的缓冲与解析，不限制宿主自定义 HTTP handler 在交付响应前已经分配的内存。预算按响应或行计算，不是进程总内存上限；并发请求、缓冲池、字符串、JSON 对象及音频副本仍会叠加。

### Current Scope

- Implemented: chat/completion, provider-neutral JSON Object/JSON Schema response formats, streaming SSE parsing, TTS, ASR, image generation, image edit, and the business-neutral QuestionGeneration Harness.
- Production readiness already covered: `HttpClientFactory`, provider/model timeout, exponential retry with `Retry-After`, provider concurrency limit, streaming cancellation, token usage mapping, provider-neutral error classification, Activity tracing, provider capability validation, rate limiter abstraction, circuit breaker abstraction, log sanitizer, provider-neutral secret lookup, payload limits, and cost accounting hooks.
- `ConcurrencyLimit` is shared across each built-in provider's capabilities within one DI container. Provider names are case-insensitive; separate providers and root containers have independent permits. Retries retain their permit, and streaming retains it until its enumerator is disposed. This is not a distributed quota or a dynamically resized limit.
- Production extension points: `IAIRateLimiter`, `IAICircuitBreaker`, `IAILogSanitizer`, `IAISecretProvider`, and `IAICostReporter` can be replaced by application hosts without changing provider code.
- Current constraint: DeepSeek remains chat-only and is explicitly blocked for TTS, ASR, image generation, and image edit configuration.
- QuestionGeneration deliberately excludes distributed Attempt storage, task scheduling, persistence, business question definitions, resources, and human-review APIs; application hosts own those responsibilities.
- Planned next: distributed quota/circuit state, real cost sinks, richer observability, and optional host-side durable QuestionGeneration execution. See `../docs/framework-optimization-roadmap.md`.

### 调用结果与成本报告

AIProductionPipeline 以模型调用和解析结果判断成功。调用方取消、主动结束流不会增加
熔断失败计数；已观察到的流用量仍交给成本报告器。报告器或熔断结果记录器失败只记录
策略名称和异常类型，不覆盖模型结果或原始异常。准入检查失败仍会阻止调用。
成本报告是尽力而为的观测接口，不能用作需要事务保证的计费账本。

Chat 与 Media 共用 AIHttpExecution 的每次尝试超时、瞬时错误重试和取消分类，
并共用 AIProviderErrors 解析 OpenAI 及顶层错误信封。每次重试重建请求和正文；
调用方取消立即结束。流式数据开始返回后不自动重试，避免重复输出。

流式 Chat 的 Timeout 覆盖请求建立及后续读取。请按到达顺序拼接文本，读完整个枚举再确认成功。结束原因和用量可能分别到达，不能按更新条数、位置或第一条 `FinishReason` 判断读取完成。未收到用量时保留未知状态。提前退出时释放枚举器。

Chat Completions 以 `[DONE]` 或有效的 `finish_reason` 为完成依据。缺少两者而断开时返回 `ResponseInvalid`，已交付的文本不重发。Azure Responses 必须收到其协议的终止事件。调用方取消保留取消异常，超时返回 `AITimeoutException`。
