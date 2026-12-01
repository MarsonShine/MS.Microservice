# SelfManaged Outbox 死信重放验收

2026-12-01 在 Windows、.NET SDK 11.0.100 上运行。基线为 `f5619da`。使用实际 SQLite、`IFailedMessageOperations`、SelfManaged 发布器和可记录已发送消息的测试传输。[实现与状态转换](../../../MS.Microservice.Messaging/docs/outbox-replay.md)

| 验收项 | 观测 |
| --- | --- |
| 非法 JSON、未注册的版本、正文事件 Id 与信封不一致 | 基线三个用例都返回 Accepted；修复后均返回 InvalidState。状态仍为 DeadLettered，次数 4、错误码、失败时间、下次尝试时间和完整信封与原始记录相同 |
| 显式修复后再次重放 | 当前契约验证成功后返回 Accepted；第二次请求返回 InvalidState。发布器确认一条消息，Id 和正文与原事件一致 |
| 两个运维请求交错 | 首次请求已读取并验证，第二个作用域在首次实际 UPDATE 之前先完成重放。第二个返回 Accepted，第一个返回 InvalidState，库中状态为 Pending |
| 条件更新前修改正文 | 第二个作用域只修改正文，保留死信状态；首次请求不会把改后的无效正文排入发送队列 |

并发场景使用 EF 命令拦截器确定两次数据库操作的先后顺序，不依靠计时或线程调度。[回归测试](../../../MS.Microservice.Messaging/test/MS.Microservice.Messaging.SelfManaged.Tests/ReplayTests.cs)

```powershell
# 基线代码与新增的三个契约拒绝用例
dotnet test MS.Microservice.Messaging/test/MS.Microservice.Messaging.SelfManaged.Tests -c Release --filter FullyQualifiedName~OutboxReplayPreservesInvalidFailure --logger 'console;verbosity=normal' -p:NuGetAudit=false
# 修复后完整 Messaging 方案
dotnet test MS.Microservice.Messaging/MS.Microservice.Messaging.slnx -c Release --no-restore --verbosity minimal
```

完整方案通过 167 项、失败 0 项、跳过 12 项。分项为 Abstractions 44、RabbitMQ 36、Wolverine 22、SelfManaged 60、IntegrationTests 本地用例 5。12 项真实 PostgreSQL / RabbitMQ 集成测试由环境开关控制，本次未开启。未测真实数据库上的并发重放耗时。
