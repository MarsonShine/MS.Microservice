# Agent Harness V1.1 第二阶段验收

基线为 `75c559b`，候选为本记录所在的 P2 提交。按[第二阶段计划](../../agent-harness-v1/v1.1-hardening-plan.md#stage-2)验证领域契约。使用 Windows、本地 .NET SDK 11.0.101、Release、受控 HTTP 和 WSL 中的隔离 PostgreSQL 16.4。

## 行为对照

| 编号 | 基线问题或缺口 | 操作与实际结果 |
| --- | --- | --- |
| P1-01 | 70,000 字符目标没有发出 HTTP，却占用 1 次请求。另在领取后撤权复现相同多计。 | 两种情况均零发送、零请求占用、零费用、零未报告数。2 次有可信回执的请求按实际结算为 0.08。响应不明保留上界，强制退出后 1 次预留仍在。仅剩 1 次额度时降级和瞬时错误均未发出第 2 次。 |
| P1-02 | 480 元成交后再询价 490 元，原引用被错误判为 `Revise`。 | 草稿固定报价步号、供应商和版本。原引用通过，替换成成交后的报价被拒绝，即使报价内容完全相同。成交前变价为 490 元仍需重新审批，510 元零提交。 |
| P1-03 | 清理快照后只能看到发生过审批，无法比对决定人或核实依据。 | 在独立库中审批、丢失回执、人工核实后清理过期快照。授权审计可比对两名处理人、规则版本、原操作键和凭据指纹。普通回放没有审计扩展，跨租户和无权访问被拒绝。迟到的同键启动不产生新操作，独立账本始终为 1 笔。 |
| P1-04 | 验收器移交缺少说明，模型移交可能直接输出私有值。 | `RequestHelp` 和 `NeedsHelp` 都给出可执行的移交提示，无成功答案。仅展示领域预先列出的原句，未识别文本改用安全说明。 |
| P1-05 | 原启动方式只绑定版本号，不能比对同版本原文。 | 同键换版本或换内容均被拒绝。原文缺失或被替换时不推进。恢复后用原操作键查证，一次发送、一次查证、一笔效果。原文未随输入引用落入快照。 |
| P1-06 | 全部历史都进入下一次请求，无法单独排除内部材料及大段旧证据。 | 内存和持久化入口都从三条记录中选择第 6 步，省去 80,000 字符旧记录与内部材料。引用未展示的第 2 步需修正，验收器仍取得完整授权事实。撤回读权后不再调用选择器。伪造步号或关键内容超限均在发送前停止。 |
| P1-07 | 字符串校验由各工具自行实现，缺少可共享的字段定义。 | 保持普通工具，增加按同一 DTO 生成的参数说明和绑定。受控 HTTP 消息中的 Schema 与本地一致。10 类无效输入在读写路径均零派发。相同字段改变顺序只写一次，冻结内容和处理器收到的参数一致。 |

可从 [ModelBoundaryTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)、[VersionedInputTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/VersionedInputTests.cs)、[ContextSelectionTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ContextSelectionTests.cs)、[StructuredToolTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/StructuredToolTests.cs)、[WriteRecoveryTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests/WriteRecoveryTests.cs)及[示例测试](../../../test/MS.Microservice.Samples.AgentHarness.Tests/)复跑。

## 构建与复验

- 按仓库 `nuget.config` 还原后，显式构建 AI 解决方案，0 警告、0 错误。AI 399 项、示例 26 项、架构 46 项通过。10 份 TRX 合计 471 项，无失败或跳过。直接覆盖 Harness 的测试为内核与适配器 131 项、数据库 7 项、示例 26 项。
- 两次执行专用库迁移均成功。核对事务回滚、并发领取、事件失败、旧执行者迟到和进程退出。8 组客服和 9 条采购离线流程通过。丢回执和退出码 86 的场景在独立进程中恢复，均只有 1 次下单、1 张订单。

本机日志和 TRX 位于 `artifacts/agent-harness-v11/`。故障对照见 `p2-red-*.log`、`p2-reservation-red-t.log`、`p2-audit-red-db.log`。最终记录见 `p2-trx/`、`p2b-trx/`。初次构建提示的测试及示例排版问题已修正。

## 接入边界

见[升级说明](../../agent-harness-v1/getting-started.md)。输入引用由宿主授权、按版本读取，不能用内容标识代替鉴权。示例采购领域版本为 `v1.2`，两个写工具的版本为 `2`，这些编号独立于骨架版本。旧采购请求必须保留匹配旧载荷的宿主。审计指纹用于与已有资料比对，无法从中还原凭据。数据库表结构未变，使用原显式迁移。
