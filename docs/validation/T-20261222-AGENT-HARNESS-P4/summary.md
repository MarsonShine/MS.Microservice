# P4 安全写入验收

## 运行方式

按[保存和恢复运行](../../../MS.Microservice.AI/README.md#保存和恢复运行)配置隔离测试库并执行显式迁移。在仓库根目录使用 .NET 11 Release 构建并测试 `MS.Microservice.AI/MS.Microservice.AI.slnx`。测试用真实 PostgreSQL 16.4 保存内核状态，另用独立文件记录外部调用。模型采用脚本和受控 HTTP 传输。

## 结果

[进程故障测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests/WriteRecoveryTests.cs)每次启动新的测试宿主，在指定位置退出。外部服务逐次追加记录，不会替内核去重。

| 退出位置 | 重启时外部调用次数 | 恢复后的行为 | 最终调用次数 |
| --- | --- | --- | --- |
| 发送意图提交前 | 0 | 使用已冻结的原请求首次发送 | 1 |
| 外部写入后、本地回执提交前 | 1 | 进入待核对，按原键查证一次 | 1 |
| 本地结果提交后 | 1 | 直接继续决策 | 1 |

[安全写入测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/SafeWriteTests.cs)覆盖错键、错摘要、错内容、回执丢失、相同意图重复提案、不同载荷冲突、明确拒绝、等待、取消、核对次数和窗口用尽。只有明确未生效、下游保证仍有效且剩余预算充足时，后续单步才能原样重试。人工核实权限独立，确认未生效不会自行重发。

[模型边界测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)用受控响应经历两次发送和一次写入。模型可见已校验的回执，不能将查询工具转换成写入。费用按两次回执计入 0.08 个测试货币单位。

AI 解决方案 Release 构建 0 警告、0 错误。332 项测试通过，含 67 项内核与适配器测试、4 项 PostgreSQL 测试，0 失败、0 跳过。未连接真实业务服务。幂等期限和“确定未生效”的承诺仍需接入方依据下游能力给出。
