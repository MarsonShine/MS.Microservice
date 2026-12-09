# 内置源生成器的兼容性验证

## 重试日志

`dotnet test test/MS.Microservice.Core.Tests -c Release --filter FullyQualifiedName~Resilience` 通过 66 项。另将原实现和生成日志的实现接到同一个记录器，分别执行成功、结果重试、可重试异常和不可重试异常。22 条日志覆盖全部 7 个模板，逐条比对级别、数字事件 ID、消息文本、模板、参数键值、异常类型和消息均相同。

数字事件 ID 延用 0。生成器同时提供方法名作为 `EventId.Name`，旧入口的名称为 null。按名称筛选的日志接收方会看到这项变化。

## 通知收件箱

`dotnet test test/MS.Microservice.Notifications.Tests -c Release --filter FullyQualifiedName~LocalNotificationInboxTests` 通过 27 项。持久化通知及 UTC 已读时间戳的实际字节与旧序列化调用逐字节相同，读取相同内容后得到相同的消息与已读时间。测试同时覆盖恰好达到字节上限、超出一个字节、损坏收据、跨实例读取和并发标记已读。
