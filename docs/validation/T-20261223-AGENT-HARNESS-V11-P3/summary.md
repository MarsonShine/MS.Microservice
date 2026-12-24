# Agent Harness V1.1 第三阶段验收

对照[第三阶段计划](../../agent-harness-v1/v1.1-hardening-plan.md#stage-3)，行为基线为 `4d5c0fb`，公共契约和历史运行基线为 `d2171a3`。冻结版本是首次加入本记录的提交，在仓库根目录执行下列命令即可取得完整版本号。

```powershell
git log -1 --diff-filter=A --format=%H -- docs/validation/T-20261223-AGENT-HARNESS-V11-P3/summary.md
```

## 职责与边界

- [RunState](../../../MS.Microservice.AI/src/MS.Microservice.AI.AgentHarness/RunState.cs) 计算控制请求、执行归属、回执和下一状态。时间由调用方传入。[RunJournal](../../../MS.Microservice.AI/src/MS.Microservice.AI.AgentHarness/RunJournal.cs) 负责快照和事件的版本提交。
- [AgentBudget](../../../MS.Microservice.AI/src/MS.Microservice.AI.AgentHarness/AgentBudget.cs) 集中预留和结算。两种入口共用授权、模型数据筛选、提案校验与验收。等待外调前后的授权检查都保留。内存入口继续拒绝写入。
- 报价、草稿、订单和保修材料由所属领域类型解析。公共注释说明了输入缺失、撤销请求、核对及重试责任。未引入新的公共策略接口。
- [决策契约](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/DecisionContractTests.cs)对比两种入口的查询超时、重试后成功和撤权。停止原因、证据内容、答案及预算一致。[客服和采购](../../../test/MS.Microservice.Samples.AgentHarness.Tests/DomainBoundaryTests.cs)共用同一只读用例，两者都能保留证据步号，要求修正无效引用，移交后回放无外调。

## 行为对照

固定时钟、输入、脚本和故障顺序。执行者、操作键和审批编号用首次出现的顺序或与原键的对应关系比较。逐事件比较版本、类型、状态、步号、预算、归属、操作和审批关联、尝试及核对次数，再比较终态、原因、调用次数和独立账本。8 份规范化 JSON 的完整 SHA-256 摘要逐份一致，表中记录前 10 位便于核对。表中决策和工具列为预算用量，核对次数单独计算。脚本没有发送模型请求，费用为零。

| 场景 | 终态与原因 | 版本 | 决策 / 工具 | 目标复核 / 查证 | 账本笔数 | 摘要前缀 |
| --- | --- | --- | --- | --- | --- | --- |
| 普通写入 | Succeeded / Accepted | 8 | 2 / 1 | 0 / 0 | 1 | `5B3A9D92D3` |
| 拒绝批准 | Failed / ApprovalDeclined | 5 | 1 / 0 | 0 / 0 | 0 | `864D8C278C` |
| 准备后暂停再恢复 | Succeeded / Accepted | 10 | 2 / 1 | 0 / 0 | 1 | `BEC101CAE7` |
| 启动后取消 | Cancelled / Cancelled | 2 | 0 / 0 | 0 / 0 | 0 | `8A0898577A` |
| 落账后丢回执 | Succeeded / Accepted | 10 | 2 / 1 | 0 / 1 | 1 | `3C7536C9F1` |
| 审批后发送并中断 | Succeeded / Accepted | 13 | 2 / 2 | 1 / 1 | 1 | `C8E28585ED` |
| 等待审批后批准 | Succeeded / Accepted | 11 | 2 / 2 | 1 / 0 | 1 | `0C1A638757` |
| 完成后再运行 | Succeeded / Accepted | 8 | 2 / 1 | 0 / 0 | 1 | `6ECBBAB071` |

普通写入依次记录启动、决策领取和完成、准备、写入领取和完成、最后一次决策领取和完成。暂停与恢复插在准备和写入之间。丢回执后追加查证领取和完成。审批路径用申请、决定和目标复核替代普通准备。发送中断后直接记录中断和查证，没有第二次写入领取。取消和拒批分别止于取消请求和审批决定。

## 源码、二进制与旧运行

1. 从 `d2171a3` 导出并构建四个 Harness 项目。以原包做 `PackageValidationBaselinePath`，开启包验证、ApiCompat 和参数名检查。契约、内核、适配器、PostgreSQL 四包都通过。仓库构建布局检查和已有包 API 检查另外执行，已有包共 17 个。
2. 用只调用 V1 API 的独立调用方，替换四个引用后重新编译通过。另保留原调用方 DLL，核对摘要不变，只替换运行目录中的四个库。该进程加载新库并读取 V1 生成的本地存储和独立账本副本。二进制结论限于此调用方与上述公共契约检查。
3. 恢复前比对运行、输入和定义版本、期限、预算、执行标识、操作键、请求摘要、审批编号和消费时间。旧事件可读，条数与版本一致。暂停 v5 恢复到成功 v10，待批 v4 批准后到成功 v11，已消费批准且发送中的 v8 经接管和一次查证到成功 v13。已完成 v8 保持不变，额外决策和外调均为零。每份账本最终只有一条匹配原请求的记录。
4. 这组旧运行沿用兼容的领域配置。第一、二阶段新增的事务、授权和模型数据限制仍生效。采购示例已升级写入契约，不能用当前宿主强行重放旧版采购请求。按[接入指南](../../agent-harness-v1/getting-started.md)保留匹配版本的宿主。

## 阶段检查

Windows、.NET SDK 11.0.101、Release、隔离 PostgreSQL 16.4。按仓库配置还原并显式构建 AI 解决方案，0 警告、0 错误。专用库连续迁移两次。AI 400 项通过，其中内核与适配器 132 项、真实数据库 7 项。示例 28 项、架构 46 项通过。10 份 TRX 共 474 项，无失败或跳过。8 组客服和 9 条采购离线流程通过，退出码 86 后换进程核对，只有一次下单和一张订单。

首次同时运行打包、AI 和示例检查时，2 项内核与 1 项客服测试在 Windows 的 `File.Move` 替换快照时收到 `UnauthorizedAccessException`。堆栈都指向与 V1 一致的 `LocalRunStore.TryCommitAsync`。原日志和 TRX 保存在 `p3-ai.log`、`p3b-sample.log`、`p3-trx/` 和 `p3b-trx/`。没有修改存储行为或跳过用例，单独复跑 7 个相关变体全部通过。将构建、测试与打包错开后，以上整批检查通过。未确认最初拒绝访问的具体原因。

本机材料在 `artifacts/agent-harness-v11/`。最终测试见 `p3c-trx/`，调用方在 `consumer/`，V1 原始样本在 `seed-v1/`，对照轨迹在 `trace-p2/` 和 `trace-p3/`，已有包报告为 `api-p3.json`。未调用真实模型或供应商。
