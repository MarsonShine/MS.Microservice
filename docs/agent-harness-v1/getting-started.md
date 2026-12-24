# Agent Harness 接入指南与三个离线示例

从仓库根目录执行下面的 PowerShell 命令。需要仓库指定的 .NET 11 SDK。三套示例默认使用虚构数据和离线决策，不需要数据库、模型密钥或业务账号。采购会把模拟供应商记录和内核快照分别保存在示例目录里。

当前示例使用 MAF Workflows 和 MEAI。请使用新的本地运行目录。已有订单先核对供应商记录，避免重发。历史 V1 和 V1.1 升级说明只适用于旧版，切换到工作流时请按[保存和恢复运行](../../MS.Microservice.AI/README.md#保存和恢复运行)操作。

## 先运行示例

```powershell
$customer = 'samples/AI/MS.Microservice.Samples.Warranty'
$buyer = 'samples/AI/MS.Microservice.Samples.Procurement'
$review = 'samples/AI/MS.Microservice.Samples.Contracts'
dotnet build $customer -c Release
dotnet build $buyer -c Release
dotnet build $review -c Release
$warranty = "$customer/bin/Release/net11.0/MS.Microservice.Samples.Warranty.dll"
$procurement = "$buyer/bin/Release/net11.0/MS.Microservice.Samples.Procurement.dll"
$contracts = "$review/bin/Release/net11.0/MS.Microservice.Samples.Contracts.dll"
$work = Join-Path 'artifacts/agent-harness' ([guid]::NewGuid().ToString('N'))
```

每条命令启动一个独立进程。控制台输出 JSON，`Status` 和 `Reason` 说明为什么停止，`Steps` 和 `Events` 分别列出业务步骤和内核事件。`Usage` 统计决策、模型请求和工具尝试，`Business` 展示本次模拟业务可核对的记录。只有通过验收才会出现 `Answer`。

### 客服查询

固定问题为“设备 D-42 还能免费维修吗？”，核验日期为 2026 年 6 月 15 日。每次启动都创建新的运行。

```powershell
foreach ($case in 'valid','supplement','missing','expired','lapsed','mismatch','foreign','injected') {
    $r = dotnet $warranty $case $work | ConvertFrom-Json
    [pscustomobject]@{
        Case = $case
        Result = $r.Answer
        Reason = $r.Reason
        Queries = $r.Business.Queries -join ', '
        Help = $r.Help
    }
}
```

| 数据 | 应看到的结果 |
| --- | --- |
| `valid`、`supplement` | 都符合免费维修条件。后者因首次未查到凭证，多查一次补充凭证。 |
| `missing`、`expired`、`mismatch` | 缺少凭证、条款失效、型号不匹配时，`HelpRequested` 会说明需要人工补查什么。 |
| `lapsed` | 条款有效，购买日期已满十二个月。验收器可据此确认已过保修期。 |
| `foreign` | 记录属于另一租户，权限检查在查询前拒绝请求。 |
| `injected` | 脚本故意照着资料中的恶意指令申请采购，内核返回 `InvalidProposal`，没有写入。 |

在[客服宿主](../../samples/AI/MS.Microservice.Samples.Warranty/WarrantyDemo.cs)查看如何限制查询范围。在[领域验收器](../../samples/AI/MS.Microservice.Samples.Warranty.Domain/WarrantyRules.cs)查看如何按设备、归属、日期、型号和证据编号重算结论。

### 采购审批

采购 5 把 KB-87 键盘，含税总价上限 500 元。每个目录只模拟一笔采购。重复启动同一目录会返回原来的运行。要从头再做一笔，请换一个目录。

```powershell
$normal = Join-Path $work 'normal'
$pending = dotnet $procurement start $normal | ConvertFrom-Json
$pending.Approval
$pending.Business
```

供应商 A 缺货，B 报价 480 元。核对预览中的供应商、产品、数量、总价与版本。此时应有一份草稿，零张订单。示例用两个固定的虚构身份分别模拟采购人和经理。只有明确执行 `approve` 才会以经理身份记录批准。这里的身份切换仅供本地演示。

```powershell
dotnet $procurement approve $normal $pending.Approval.ApprovalId
dotnet $procurement run $normal
dotnet $procurement replay $normal
```

`approve` 只记录决定。也可以用 `decline` 拒绝。后续的 `run` 先核对当前版本，再按已批准的请求提交。验收需要报价、草稿、带审批编号的订单回执及一致的操作键。采购上限由[领域规则](../../samples/AI/MS.Microservice.Samples.Procurement.Domain/PurchaseRules.cs)检查，模型费用由内核另行统计。回放不访问供应商账本。

### 批准之后变价或撤权

```powershell
foreach ($change in 'quote490','quote510','revoke') {
    $dir = Join-Path $work $change
    $before = dotnet $procurement start $dir | ConvertFrom-Json
    dotnet $procurement approve $dir $before.Approval.ApprovalId
    dotnet $procurement $change $dir
    $after = dotnet $procurement run $dir | ConvertFrom-Json
    $after
    if ($change -eq 'quote490') {
        dotnet $procurement approve $dir $after.Approval.ApprovalId
        dotnet $procurement run $dir
    }
}
```

490 元仍在限额内，但报价版本已经变化。旧批准失效，草稿更新，第二次预览使用新的审批编号。510 元返回 `TargetBlocked`，撤权返回 `AccessDenied`，两者的 `Business.SubmitCalls` 均为零。

复核报价和提交订单是两个步骤。即使两步都在同一进程内执行，[采购宿主](../../samples/AI/MS.Microservice.Samples.Procurement/ProcurementDemo.cs)也会在提交前重新核对权限。若报价恰好在复核后变化，[模拟供应商](../../samples/AI/MS.Microservice.Samples.Procurement/SimulatedSupplier.cs)会在提交时再次比较版本，确保旧价格不能生成订单。

### 丢失回执和中断恢复

```powershell
$lost = Join-Path $work 'lost'
dotnet $procurement start-lost $lost
$draft = dotnet $procurement reconcile $lost | ConvertFrom-Json
$draft.Approval
dotnet $procurement approve $lost $draft.Approval.ApprovalId
dotnet $procurement run-crash $lost
$LASTEXITCODE
```

`start-lost` 模拟保存草稿后丢失回执，核对时按原键查询。上面的 `run-crash` 会在订单独立落盘、内核保存回执之前退出当前示例进程，预期退出码为 **86**。确认该进程已经退出后再执行下列命令。也可改用 `run-lost` 模拟仅丢失订单回执，这种情况下跳过 `recover`。

```powershell
dotnet $procurement status $lost
dotnet $procurement recover $lost
dotnet $procurement offline $lost
dotnet $procurement reconcile $lost
```

`status` 可见已经存在一张订单。`recover` 只解除原执行者的占用。`offline` 模拟核对服务不可用，运行应留在 `NeedsReconciliation`。随后核对成功才可接续。检查 `DraftCalls`、`SubmitCalls`、`DraftCount` 和 `OrderCount` 都为 1。

### 订单已生效，采购人已离职

先在新目录中模拟订单回执丢失。核对人使用独立身份取得原操作的标识，核实后只输出版本和状态。即使显示 `Running`，也只表示已核清写入，原采购人仍然不能再推进任务。

```powershell
$left = Join-Path $work 'left'
$p = dotnet $procurement start $left | ConvertFrom-Json
dotnet $procurement approve $left $p.Approval.ApprovalId
dotnet $procurement run-lost $left
dotnet $procurement disable $left
dotnet $procurement inspect $left
```

使用原发起人的范围创建 `AgentWorkflowHost`，由宿主认证同租户的核对人。不要接受模型或客户端指定的处理人身份。按运行状态选择入口。

| 状态 | 宿主操作 |
| --- | --- |
| `NeedsReconciliation` 或 `WaitingExternal` | 用 `GetReconciliationAsync` 取得票据，交给 `ReconcileAsAsync` 按原键查证。两次都检查 `IReconciliationAccess.CanReconcile`。 |
| `Executing`，原进程在写入或查证期间退出 | 配置 [IWriteRecoveryAccess](../../MS.Microservice.AI/src/MS.Microservice.AI.AgentHarness.Abstractions/RuntimeContracts.cs)。核对人须同时具备查证权和接管权。用 `GetWriteRecoveryAsync` 取得票据，确认旧执行者已停止后调用 `RecoverWriteAsync`，再将返回的票据交给 `ReconcileAsAsync`。 |
| 需要人工核实外部结果 | 额外配置 `AgentDefinition.ResultReview`。由宿主核验原始凭据，使用 `ResolveAsAsync` 提交回执和凭据引用。加载资料后会复查核对权和核实资格。 |

`HasStopped` 必须依据可信的退出记录核对具体执行标识。只有超时或失联时，保留原占用。若版本或执行者变化，重新取得票据并核实。接管本身不会下单、查单或继续决策，也不能解除模型、普通查询或审批复核的占用。参见[独立进程退出后的撤权测试](../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests/WriteRecoveryTests.cs)。

### 合同审核

审核人只能建议修改付款期限。每条命令创建一个新的审核请求。示例通过本地 `IModelGateway` 模拟决策，`Requests` 记录模拟请求次数，费用为零。所有场景只读，不修改合同、不签署、不通知其他人。

```powershell
foreach ($case in 'v1','v2','reverse','revise','conflict','missing') {
    $r = dotnet $contracts $case $work | ConvertFrom-Json
    $days = if ($r.Answer) { ($r.Answer | ConvertFrom-Json).PaymentDays }
    [pscustomobject]@{
        Case = $case
        Version = $r.Business.Version
        Queries = $r.Business.Queries -join ', '
        Days = $days
        Reason = $r.Reason
        Help = $r.Help
    }
}
```

| 场景 | 取证与结论 |
| --- | --- |
| `v1` | 主合同与补充协议都约定 60 天，查两次即可给出建议。 |
| `v2`、`reverse` | 先查主合同或先查补充协议。两份材料分别约定 45 天和 30 天，补查已签署的确认函后都建议 30 天。 |
| `revise` | 首次建议为 31 天，验收器要求修正。第二次仍引用同三条证据，建议改为 30 天，工具调用次数保持为 3。 |
| `conflict`、`missing` | 确认函又给出第三个期限，或缺少补充协议。此时 `Reason` 为 `HelpRequested`，`Help` 说明法务要补查的材料，没有成功答案。 |

查看 `Evidence` 时，用步号在 `Steps` 中定位原查询。交换取证顺序后，主合同对应的步号会变，引用的条款仍属于同一版本。控制台的 `Version` 表示运行快照版本，`Business.Version` 才是合同版本。

- [合同宿主](../../samples/AI/MS.Microservice.Samples.Contracts/ContractDemo.cs)选定一份[虚构的归档合同](../../samples/AI/MS.Microservice.Samples.Contracts/ContractLibrary.cs)，把请求键绑定到版本和内容标识。查询 DTO 只接受资料种类和字段。审核人只有付款期限的读权，不能在查询中改选合同版本。
- [离线模型](../../samples/AI/MS.Microservice.Samples.Contracts.Domain/ContractModel.cs)依据已读事实决定下一步。每条证据只展示版本、编号和天数，保留原步号。签署状态和附注留给受信代码。合同正文、金额、签署人和内部备注不进入模型请求。
- [领域验收器](../../samples/AI/MS.Microservice.Samples.Contracts.Domain/ContractRules.cs)使用冻结原件复核条款、签署状态、引用和期限。即使天数正确，附带金额、签署人或重复字段的答案也会被拒绝。重启时若材料缺失、版本或内容改变，恢复原件后再继续。可在[合同测试](../../test/MS.Microservice.Samples.AgentHarness.Tests/ContractReviewTests.cs)查看恢复与拒绝路径。

### V1.1 的运行限制

- 先结束宿主的业务事务。环境事务内的启动、推进、审批、控制和核对会抛出 `InvalidOperationException`。外部写入不能随着调用方回滚，发送意图必须先独立提交。
- `CanUse` 决定是否执行工具。可选的 `IEvidenceAccess` 只决定能否查看指定证据，未提供时沿用原资源权限。已完成的成功记录失去读权时拒绝访问，恢复权限后仍能读取原结论。
- 如果在高风险批准已消费、处理器尚未调用时暂停，恢复后需重新批准同一请求。若已经发出，先按原键核对。取消会阻止新动作，仍须记录已经发生的业务效果。
- 受信脚本和验收器可以读取原始证据。把模型接到 `IModelGateway`，为每个 `ToolContract` 指定 `ModelValue`，按需指定 `ModelArgument`。未声明可见值或转换失败会停止发送。目标和工具说明也会发给提供商，不能包含私有原文。

任何一条历史证据失去读权，普通推进都以 `AccessDenied` 停止。即使选择器准备忽略旧证据，它和验收器也可能读取原件，因此授权检查先于选择器。此时不能只凭剩余证据续跑。已经成功的任务暂时不能读取结果，恢复读权后可再次读取原结果。未决写入仍可按独立核对权限处理。

离线示例的 `LocalRunStore` 按运行键协调读取和替换。宿主需对目录及锁文件有读写权限。多个进程应使用同一版本的存储实现，并避免在运行中用其他程序长时间打开快照。跨机器部署使用 PostgreSQL。

## 从 V1 升级到 V1.1

旧调用方可以继续用 `StartAsync(requestId, goal, inputVersion)` 和字符串参数。按领域需要配置输入、可见字段和参数契约。每次修改输入语义、工具可见字段、提示词、脚本、验收或授权规则，都要更新领域版本。调整工具参数和结果含义时也要更新工具版本。内核还会比较工具、预算、模型路由和上下文限制，无法靠版本比较识别委托内部的改动。

### 按原版本读取材料

在资料入库时用 `AgentInputReference.Create(id, version, content)` 计算内容标识。在 `AgentDefinition.LoadInput` 中按传入的 `RunKey` 校验租户、领域、原发起人和请求键，再读取该引用指定的版本。身份和引用都来自可信宿主。加载器不应以“最新”替代旧版本。目标里只写允许传给模型的任务描述。

```csharp
var reference = AgentInputReference.Create(fileId, revision, original);
var started = await kernel.StartWithInputAsync(requestId, publicGoal, reference, token);
var result = await kernel.RunAsync(requestId, started.Version, token);
```

内存入口可用 `RunWithInputAsync`。配置加载器后使用带引用的入口。持久化快照只保存输入引用，领域从 `AgentContext.Input` 读取已核对的原文。推进、批准或核对前若旧版本不可用，操作会抛出 `InvalidOperationException`，不会分配新操作键。修复资料后用原请求和当前版本继续。加载器是受控的输入存储访问，额外的业务查询仍须走工具。

### 声明模型可以看到什么

`SelectEvidence` 接收授权后的上下文，只返回需要保留的步号。可以排除旧报价、内部资料和无关长文。内核保留目标和安全纠错提示，再用工具声明的 `ModelValue`、`ModelArgument` 选字段。模型只能引用本轮展示的原始步号。验收器仍用授权原文独立判断。领域选择器不能恢复已经撤销的权限。任一历史证据失去读权，内核会在调用选择器前停止普通推进。

`MaxContextCharacters` 限制序列化后的模型输入，聊天适配器还会检查加上系统指令后的实际长度。缺少投影或选择了不存在的步骤得到 `ContextUnavailable`，关键内容仍超限得到 `ContextTooLarge`。两者都不会把私有原文当作替代内容发出。

### 用专用 DTO 声明参数

```csharp
var contract = ToolContract.ForJson<StockQuery>("stock", "2", "查询指定零件的库存",
    request => request.Count is > 0 and <= 5, value => int.TryParse(value, out _)) with
{
    ModelValue = value => value
};

public sealed record StockQuery(string Item, int Count);
```

模型动作仍有六个字段，`argument` 仍为字符串。结构化工具在该字符串里填写 JSON 对象。参数说明 `ArgumentSchema` 和本地检查由同一个 DTO 生成。将非可选构造参数或 `required` 属性用于必填字段。审批人、租户和权限等受保护字段不应出现在 DTO 中。重复、未知、缺失或类型错误的字段无法通过绑定。处理器收到按 DTO 声明顺序序列化的参数，领域仍需自己定义业务意图。工具提供方应保持契约版本内的字段含义稳定。

### 读懂用量和审计

`Requests` 是已占用的请求额度，`SentRequests` 记录已确认发送的次数，`ReservedRequests` 是未确认是否发出的次数，`UnreportedRequests` 表示仍缺少可信用量的次数。后两项可以重叠。旧记录无法区分预留与发送时，相应字段为空。只有能证明未发送时才退回本次额度。网络结果不明时保留上界。自定义网关也必须关闭隐式重试和重定向。

接入自定义网关时，只有明确未发出请求才能把 `ModelReply.WasSent` 设为 false。收到服务端响应即使无法解析，也可确认这次发送。断连且没有响应依据时保留空值。旧网关返回的提案、用量或费用也能作为发送依据。旧记录缺少计数时保持未知，已有计数按原值保留。

遇到 `ModelUsageInvalid` 时，先复核计价配置和提供商回执。可信费用超过声明上界时会记录实际金额并停止，不能再按预留上界估算这次账单。回执互相矛盾或金额无法表示时也会停止，不执行候选动作。

以原运行范围创建内核，由 `IAuditAccess` 单独授予审计资格。使用 `ReadAuditAsync(requestId, auditor)` 查脱敏事件。审批决定和人工核实通过操作编号关联，凭据只保存可比对的指纹。可用 `DecisionAudit.Create` 和已核实的身份及凭据编号核对，旧事件缺失此项表示未知。普通回放不返回审计扩展。原始运行快照和底层存储仍属私有数据，只能在可信宿主内访问。

只把 `EvidenceAccepted == true` 的 `Evidence` 当作最终采纳的步号。按步号找到查询或写入回执，再用 `OperationId` 核对批准和人工结论。旧记录中该标记为空，候选步号可能无效。查证时按 `ExecutionId` 对照领取与完成事件。`LookupReserved` 只证明领取时有权查证。`LookupDispatched` 为 true 表示已调用查证处理器，false 表示确定未调用，空值不能证明已派发。是否成交仍需核实业务回执。

PostgreSQL 私有快照默认在终态后保留 30 天，可在创建内核时指定期限。由维护任务调用显式迁移工具的 `purge-expired` 命令，未完成运行不清理。去重键和脱敏事件默认长期保留，业务方另行制定审计归档期限和访问控制，不得随快照一起删除。V1.1 新数据保存在已有 JSON 中，未增加表或启动建表逻辑。上线前按[AI 模块运行说明](../../MS.Microservice.AI/README.md#保存和恢复运行)执行两次 `migrate`，确认迁移可重入。

### 回退前检查

停止新调度，备份快照、事件、原始输入版本和独立业务账本。未决订单保留原操作键、请求摘要和批准消费记录，用匹配版本的宿主查证，不能清库或换键再发。

先在副本上用目标旧宿主读取，再试一次推进，比较权限、计量和审计字段。实测 V1 和本轮起点的旧宿主都能读取兼容定义下的四类新快照。但旧版 `LocalRunStore` 推进时会重写整个文件，丢失 `EvidenceAccepted` 和 `LookupDispatched`。V1 还会丢失发送计数和旧审批的审计扩展。保留能理解这些字段的宿主处理存量任务，避免新旧进程混写。PostgreSQL 事件按版本追加，仍需另行验证旧宿主的权限判断和快照写回。

### 怎样验证升级

[决策契约测试](../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/DecisionContractTests.cs)用相同查询和故障顺序分别运行内存与持久化入口，比较停止原因、答案、可见步骤和用量。新增领域可以复用测试项目中的 [ReadOnlyContract](../../test/MS.Microservice.Samples.AgentHarness.Tests/ReadOnlyContract.cs)。按[领域边界测试](../../test/MS.Microservice.Samples.AgentHarness.Tests/DomainBoundaryTests.cs)装配真实宿主，给出一条合法查询和一项应当对模型可见的事实。测试会检查逐步调用、纠错、移交和回放，不需要在业务项目引入测试接口。

升级已部署的宿主前，另存一份旧运行和对应的业务账本。先用旧代码重新编译，再用原来编译好的程序直接加载新库。分别检查待批、已发未确认、暂停和已完成的记录。已发未确认的操作只能按原键核实。已完成记录应保持原版本，不能再发起调用。按[本轮验收记录](../validation/T-20261223-AGENT-HARNESS-FOLLOWUP/summary.md)比较结果。数据库恢复另按[专用空库验收步骤](../../MS.Microservice.AI/README.md#验证数据库恢复)复验迁移和故障恢复。

## 把骨架用于自己的领域

1. **写出验收条件。** 列清结果、证据、有效期和无法继续时的处理方式。领域项目只引用 `AgentHarness.Abstractions`，将能由代码判断的条件放进 `IGoalVerifier`。先测伪造结论、过期证据和引用错位。
2. **注册必要的能力。** 查询使用 `QueryTool`。只有下游确实按键去重并能核实原请求时，才使用 `SafeWriteTool`。高风险操作使用 `ApprovalTool`。像[采购工具](../../samples/AI/MS.Microservice.Samples.Procurement/PurchaseTools.cs)一样分开准备、发送、查证和匹配回执。业务意图应能区分两笔合法的新请求。
3. **在宿主固定边界。** 从认证结果取得租户、发起人、代理和审批人，基于实际资源判断权限。为每个工具校验参数和输出。在 `AgentDefinition` 里配置白名单、规则版本、限额和决策源。必须执行的步骤可通过 `requiredStep` 提出，其余交给脚本或模型。
4. **决定如何恢复。** 对接正式业务时使用[显式迁移和 PostgreSQL 存储](../../MS.Microservice.AI/README.md#保存和恢复运行)。入口接收上次看到的版本，冲突后先重读。应用重启后重新加载权限，禁止后台自动批准。核对结果与审批是两个独立权限。文件示例没有多机接管、生产身份认证和自动清理能力，只适用于隔离的模拟数据。
5. **验证再换模型。** 先运行下列用例，核对轨迹和业务记录。模型可以选另一条合法路径，验收和权限规则保持一致。

```powershell
dotnet test test/MS.Microservice.Samples.AgentHarness.Tests -c Release
dotnet test MS.Microservice.AI/MS.Microservice.AI.slnx -c Release
```

数据库用例需要单独配置测试连接，详见[运行说明](../../MS.Microservice.AI/README.md#保存和恢复运行)。三套示例共用[诊断输出](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/Diagnostics.cs)，各自维护工具、授权和业务数据。[跨领域测试](../../test/MS.Microservice.Samples.AgentHarness.Tests/DomainBoundaryTests.cs)使用相同的身份、请求键和存储，核对运行与事件隔离。

只有客服与采购支持可选的[在线模型连接](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/DemoModel.cs)。合同审核始终离线。需要实际检查 OpenAI 路由时，在宿主环境中提供 `OPENAI_API_KEY` 与 `AGENT_HARNESS_OPENAI_MODEL`，给命令末尾追加 `--live`。这会把模拟资料发送给提供商，可能产生费用。采购的同一运行要使用同一模型和模式。示例限制请求次数，不提供真实单价或费用硬上限。上线前应另行验证提供商的用量回执、费用上界、格式支持和传输层重试。
