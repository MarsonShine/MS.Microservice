# RabbitMQ 服务端取消订阅后的恢复验收

2026-11-30 在 Windows、.NET SDK 11.0.100、RabbitMQ.Client 7.1.2 上验证，代码基线为 `ae2b308`。[代码对照与会话时序](../../../MS.Microservice.Messaging/docs/rabbitmq-consumer-recovery.md)

| 范围 | 命令 | 结果 |
| --- | --- | --- |
| 基线加新用例 | `dotnet test MS.Microservice.Messaging/test/MS.Microservice.Messaging.RabbitMQ.Tests -c Release --filter FullyQualifiedName~BrokerCancellationReplacesTheLiveSession --logger 'console;verbosity=normal' -p:NuGetAudit=false` | 1 项失败，等待第二次注册 5 秒后抛出 `TimeoutException` |
| 修复后完整传输模块 | `dotnet test MS.Microservice.Messaging/test/MS.Microservice.Messaging.RabbitMQ.Tests -c Release --no-restore --logger 'console;verbosity=normal'` | 36 项通过，失败和跳过均为 0 |

回归用例通过 `AsyncEventingBasicConsumer.HandleBasicCancelAsync` 通知服务端已取消订阅，全程没有连接或通道关闭事件。新会话注册完成时，旧通道和连接已各释放一次。标记为 42 的新投递由第二个通道确认，停止宿主后共创建了两次连接。完整测试同时验证了宿主停机、未确认交付、ACK 失败、发布确认和传输上限。[消费会话回归用例](../../../MS.Microservice.Messaging/test/MS.Microservice.Messaging.RabbitMQ.Tests/ConsumerLifetimeTests.cs)

测试使用真实 RabbitMQ.Client 消费者及连接、通道接口替身。Docker Engine 命名管道不可用，本次未运行真实 Broker 的删队列与重新建队列场景。本地 Markdown 预览已核对图中的回调、会话关闭和再次订阅顺序。
