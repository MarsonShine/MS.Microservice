# RabbitMQ 单个消费者被取消后如何恢复

以消费名 `audit` 为例。默认队列名是 `ms.reference.audit`。运维删除该队列时，RabbitMQ 可以通过 AMQP 的 `basic.cancel` 通知客户端取消订阅，同时保持 TCP 连接和 AMQP 通道打开。之后即使按原配置重新创建队列和绑定，旧的消费者也需要重新订阅才能收到消息。

## 消费会话等待什么

`RabbitMqConsumerService` 为一组订阅创建一个连接和一个共享通道，用 `disconnected` 通知外层循环结束本轮会话。原来，通道关闭、连接关闭或发送 ACK 失败都会发出这个信号。只有消费者被取消时，旧代码会一直等待。

```csharp
// 原有的通道和连接事件
channel.ChannelShutdownAsync += (_, _) => { disconnected.TrySetResult(); return Task.CompletedTask; };
connection.ConnectionShutdownAsync += (_, _) => { disconnected.TrySetResult(); return Task.CompletedTask; };
// 注册所有订阅后
await disconnected.Task.WaitAsync(session.Token);
```

现在每个 `AsyncEventingBasicConsumer` 在调用 `BasicConsumeAsync` 之前，还监听 RabbitMQ.Client 的 `UnregisteredAsync`。服务端取消任何一个消费者，都会唤醒同一个等待点。回调只发送信号，清理和重连仍由原有的会话循环执行。

```csharp
consumer.UnregisteredAsync += (_, _) =>
{
    disconnected.TrySetResult();
    return Task.CompletedTask;
};
```

![basic.cancel 触发 UnregisteredAsync，结束原会话，再由外层循环按 ReconnectDelay 重建订阅。](assets/rabbitmq-consumer-recovery.svg)

退出时，`session.CancelAsync()` 通知本轮正在执行的处理器，随后释放通道和连接。外层循环等待 `ReconnectDelay`（默认 5 秒），重新连接，检查交换机、消费队列及对应死信队列，再逐个订阅。若拓扑尚未恢复，检查失败会进入下一轮重试。宿主停止时会取消等待，运维仍负责显式创建队列和绑定。[消费会话](../src/MS.Microservice.Messaging.RabbitMQ/RabbitMqConsumerService.cs) · [拓扑创建](../src/MS.Microservice.Messaging.RabbitMQ/RabbitMqTopologyProvisioner.cs)

一个会话上的其他订阅也会重建。某个必需队列长时间缺失时，整组订阅会反复重连，其他队列的消费也会受影响。对于仍存在的队列，关闭通道会让未确认的消息有机会再次投递，SelfManaged Inbox 据此用事件 Id 和消费名判断是否已经产生业务效果。已删除队列里的消息受 RabbitMQ 自身的队列生命周期约束，重新订阅只影响之后的消费。

回归用例保持连接和通道不发送关闭通知，直接对真实 SDK 消费者调用 `HandleBasicCancelAsync`。它先等第二个会话完成订阅，再投递标记为 42 的消息，确认 ACK 由新通道发出，并检查宿主停止时没有再创建连接。Broker 接口由测试替身提供。[回归测试](../test/MS.Microservice.Messaging.RabbitMQ.Tests/ConsumerLifetimeTests.cs) · [验收记录](../../docs/validation/T-20261130-B2-MESSAGING/summary.md)
