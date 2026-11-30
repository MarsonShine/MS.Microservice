# MassTransit 与 RabbitMQ 入门入口

在 .NET 服务中用 MassTransit 接入 RabbitMQ，需要配置总线连接、消费者和接收端点。官方示例说明了消息类型、交换机和队列之间的对应关系。[MassTransit 的 RabbitMQ 配置](https://masstransit.massient.com/configuration/transports/rabbitmq)

要运行本仓库中的消息示例，可以从 [RabbitMQ 基础](mq/RabbitMQ.md) 开始，再阅读 [Reference 的可靠消息与事务](Messaging-Inbox-Outbox-With-Wolverine.md)。后者介绍了当前项目的 Inbox、Outbox 与消费失败处理。
