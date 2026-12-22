# P5 高风险写入与内核冻结

使用 .NET 11 Release 和隔离的 PostgreSQL 16.4。复现入口见[审批接入](../../../MS.Microservice.AI/README.md#高风险写入和审批)，数据库测试沿用显式迁移和专用连接。

## 审批与恢复

[审批测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ApprovalTests.cs)检查预览、范围、参数摘要、目标版本和工具版本。越权读取或批准、篡改内容、拒绝、过期、撤权、目标失效及额度不足均未提交写入。批准与执行分开推进，复核目标和实际写入各计一次工具尝试。已消费的批准即使查明原请求未生效也不能重用。

[真实重启测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests/WriteRecoveryTests.cs)让子进程在待批时退出。重启后普通恢复不能触发写入，四次并发批准只产生一条决定。再次启动子进程，外部写入完成后、本地记录回执前退出。按原键核对一次后通过验收，独立文件只记录一次外部写入。

## 跨领域接入前的契约检查

[决策契约测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/DecisionContractTests.cs)验证领域必做动作优先于模型，仍受权限和预算约束。超时记录不能作为证据，第二次查询成功时使用新的证据编号。验收器可要求人工核实冲突的记录。

领域规则与写入服务的原子性仍由接入方负责。目标复核与提交之间存在时间差，提交处理器必须让下游再次比较冻结版本。测试使用模拟服务和受控模型，未连接真实业务系统。

当下游在条件写入时才发现版本变化，只有能确认未生效时才会让决策源重新查证，旧批准不会复用。已确认的高风险写入会保留审批编号，普通写入的编号为空，聊天适配器不向模型发送该编号。

AI 解决方案构建 0 警告、0 错误，352 项测试通过，其中内核及适配器 86 项、真实 PostgreSQL 5 项。架构测试 46 项通过，无失败或跳过。`build/validate-api-compatibility.ps1` 针对已有基线的 17 个包全部通过。该基线不包含新建的 Agent Harness 包。本次提交作为 P6 的内核基线。后续用提交号和路径差异检查冻结范围，不依赖人工记忆版本号。
