# 在 Lab 里按消息 ID 查 Outbox 和 Inbox

[Inbox/Outbox 实验](../../docs/labs/03-inbox-outbox.md)先停 RabbitMQ，再建一条用户档案。HTTP 请求仍可成功，因为档案和待发消息已经一起写入数据库。查一次消息 ID，看 Outbox 的待发状态。等 Broker 恢复，用同一个 ID 再查一次，就能对照发布结果和各个消费者的 Inbox。

## 一套契约足够做这项实验

Reference 和 Lab 已经共用一份 `reference.profile.changed` 定义，`.v1` 是现有路由格式的一部分。个人实验允许丢弃上一轮消息时，改动事件结构可以和发布端、消费端一起更新，再用独立的实验库和队列跑一轮。继续使用现有的契约校验和显式拓扑初始化即可。双版本读取适合发布方和消费方需要分批升级，而且旧消息还得接着处理的场景。 [当前事件与订阅](../../samples/Reference/MS.Microservice.Reference.Application/ProfileMessages.cs) · [路由格式](contract-routing-key.md)

## 一次查询能说明什么

SelfManaged 的 Lab 运维端点是 `GET /lab/messaging/messages/{messageId}`，沿用失败列表的 `LabMessagingOperations` 权限。`SelfManagedMessageStatusReader` 先按 `Outbox.Id` 查至多一条，再按 `Inbox.MessageId` 查收件记录，按 Consumer 排序。两个条件都能用现有主键。两侧都没有记录时返回 404，其中一侧没有记录时仍能看到另一侧。 [Lab 路由和权限](../../samples/Lab/MS.Microservice.Lab/Hosting/LabMessaging.cs) · [查询代码](../src/MS.Microservice.Messaging.SelfManaged.EFCore/SelfManagedMessageStatusReader.cs) · [主键映射](../src/MS.Microservice.Messaging.SelfManaged.EFCore/MessagingModelBuilderExtensions.cs)

两条查询各自在数据库投影契约、状态、时间、失败次数和错误码，消息正文和租约 token 留在表里。`recordedAtUtc` 在 Outbox 是创建时间，在 Inbox 是接收时间。只有待发或失败的记录显示 `nextAttemptAtUtc`。 [列投影测试](../test/MS.Microservice.Messaging.SelfManaged.Tests/MessageStatusReaderTests.cs)

第一次消费以前，可以用实验三的 Outbox SQL 拿到消息 ID。消费以后也可以从档案审计取；已有死信则从失败列表取。创建档案返回的是档案 ID，查询时要用审计或消息表里的 `MessageId`。 [档案审计处理器](../../samples/Reference/MS.Microservice.Reference.Application/ProfileMessages.cs) · [现有失败列表](../../docs/labs/05-diagnostics-and-permissions.md#验证权限)

```mermaid
flowchart TB
    accTitle: 发布确认和消费确认各自发生在哪一步
    O[业务事务写入 Outbox] --> S[发布器发送]
    S --> B[RabbitMQ]
    B -->|确认发布| P[Outbox 记为 Published]
    B -->|投递消息| C[业务与 Inbox 同事务提交]
    C --> A[发送消费 ACK]
```

恢复 Broker 后，`Published` 表示发布器收到确认并写下了终态。`Processed` 表示消费的业务写入和 Inbox 已一起提交。两边各写各的，消费可能比发布端写回状态还早。消费 ACK 又是在事务提交后尝试，连接这时断开，RabbitMQ 仍可能重投。查询展示两次数据库读取看到的当前状态。`failureCount` 是已记录的失败次数，重放时可能重置。 [发布状态写入](../src/MS.Microservice.Messaging.SelfManaged.EFCore/SelfManagedPublisher.cs) · [消费事务](../src/MS.Microservice.Messaging.SelfManaged.EFCore/SelfManagedReceiver.cs) · [ACK 处理](../src/MS.Microservice.Messaging.RabbitMQ/RabbitMqDeliveryHandler.cs#L33)

默认已发布的 Outbox 过 7 天可清理，已完成的 Inbox 过 30 天可清理。只看到 Inbox 时，可能是发送记录已经清理，也可能是消息来自别处。断定业务有没有执行，需要和审计结果一起看。 [保留期配置](../src/MS.Microservice.Messaging.SelfManaged.EFCore/SelfManagedOptions.cs)

## 把原来的 Lab 再做一遍

可以按实验三暂停和恢复 RabbitMQ，用同一个消息 ID 核对状态和业务审计。自动化测试用 SQLite 验证按 ID 投影及查不到记录的情况，用 TestServer 核对路由和授权。Broker 已收消息但发布确认丢失的情况，仍可以看现有的真实 Broker 用例。 [实验命令](../../docs/labs/03-inbox-outbox.md) · [Broker 确认测试](../test/MS.Microservice.Messaging.IntegrationTests/BrokerConfirmationTests.cs)

```powershell
dotnet test MS.Microservice.Messaging/test/MS.Microservice.Messaging.SelfManaged.Tests -c Release
dotnet test test/MS.Microservice.Lab.Tests -c Release --filter 'FullyQualifiedName~LabMessaging|FullyQualifiedName~RbacAuthorizationHandlerTests'
```
