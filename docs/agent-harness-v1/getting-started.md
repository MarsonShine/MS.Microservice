# 接入一个领域，跑通两种业务

从仓库根目录执行下面的 PowerShell 命令。需要仓库指定的 .NET 11 SDK。两套示例默认只使用虚构数据和脚本决策，不需要数据库、模型密钥或业务账号。采购会把模拟供应商记录和内核快照分别保存在示例目录里。

## 先运行示例

```powershell
$customer = 'samples/AI/MS.Microservice.Samples.Warranty'
$buyer = 'samples/AI/MS.Microservice.Samples.Procurement'
dotnet build $customer -c Release
dotnet build $buyer -c Release
$warranty = "$customer/bin/Release/net11.0/MS.Microservice.Samples.Warranty.dll"
$procurement = "$buyer/bin/Release/net11.0/MS.Microservice.Samples.Procurement.dll"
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

使用原发起人的可信范围创建 `AgentKernel`。由宿主认证核对人，再依次调用 `GetReconciliationAsync` 和 `ReconcileAsAsync`。两次都检查 `IReconciliationAccess`，后一次还会核对运行、操作和版本。提交人工结论用 `ResolveAsAsync`，并额外配置 `IResultReview`。不要把命令行里模拟身份切换的做法搬到生产接口。

### V1.1 的运行限制

- 先结束宿主的业务事务。环境事务内的启动、推进、审批、控制和核对会抛出 `InvalidOperationException`。外部写入不能随着调用方回滚，发送意图必须先独立提交。
- `CanUse` 决定是否执行工具。可选的 `IEvidenceAccess` 只决定能否查看指定证据，未提供时沿用原资源权限。已完成的成功记录失去读权时拒绝访问，恢复权限后仍能读取原结论。
- 如果在高风险批准已消费、处理器尚未调用时暂停，恢复后需重新批准同一请求。若已经发出，先按原键核对。取消会阻止新动作，仍须记录已经发生的业务效果。
- 受信脚本和验收器可以读取原始证据。把模型接到 `IModelGateway`，为每个 `ToolContract` 指定 `ModelValue`，按需指定 `ModelArgument`。未声明可见值或转换失败会停止发送。目标和工具说明也会发给提供商，不能包含私有原文。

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

数据库用例需要单独配置测试连接，详见[运行说明](../../MS.Microservice.AI/README.md#保存和恢复运行)。两套示例共用[模型连接](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/DemoModel.cs)和[诊断输出](../../samples/AI/MS.Microservice.Samples.AgentHarness.Hosting/Diagnostics.cs)，不共享领域提示词、工具注册和业务数据。

需要实际检查 OpenAI 路由时，在宿主环境中提供 `OPENAI_API_KEY` 与 `AGENT_HARNESS_OPENAI_MODEL`，给命令末尾追加 `--live`。这会把模拟资料发送给提供商，可能产生费用。采购的同一运行要使用同一模型和模式。示例限制请求次数，不提供真实单价或费用硬上限。上线前应另行验证提供商的用量回执、费用上界、格式支持和传输层重试。
