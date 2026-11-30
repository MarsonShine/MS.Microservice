# 业务基础模块第二批正确性验收

2026-11-30，基线 `ae2b308`，Windows，.NET SDK 11.0.100。范围为四个独立模块，重点检查共享业务事务、任务超时、消费者订阅及回源并发预算。

| 模块 | 修复前的失败证据 | 修复后验证的契约 |
| --- | --- | --- |
| Idempotency · `8f2ab2b` | SQLite 事务成功提交。关闭自动检测、清空跟踪器、清空后重新加载占位行三种情况下，新上下文重放都抛出记录未完成异常 | 业务行与响应一同持久化；关闭自动检测时，业务方未标记的字段保留数据库原值。[代码对照和跟踪状态图](../../../MS.Microservice.Idempotency/docs/response-completion.md) |
| Tasks · `bf87c51` | 处理器取消回调抛出的异常越过运行时注册的超时回调，受控时钟捕获到 `AggregateException` | 异常记录为警告，队列容量一直占用到处理器和作用域清理完毕，随后保存 `execution_timeout` 并可领取下一项。[执行设计](../../../MS.Microservice.Tasks/docs/execution-design.md#超时通知遇到抛异常的取消回调) · [红绿证据](../T-20261130-B2-TASKS/summary.md) |
| Messaging.RabbitMQ · `aa8a86c` | 客户端收到服务端取消订阅通知后，连接、通道仍打开，五秒内未建立第二次订阅 | 旧会话释放，按重连策略重新订阅，并在新通道上确认投递。[恢复时序](../../../MS.Microservice.Messaging/docs/rabbitmq-consumer-recovery.md) · [红绿证据](../T-20261130-B2-MESSAGING/summary.md) |
| Caching · `e464ca5` | 在回源并发上限为 1 时，计数监听器抛错一次。即使移除监听器，另一个冷键仍被拒绝 | 名额在异常路径中归还，后续读取新键和原键都能正常回源。[代码前后对照](../../../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/design.md#监听器抛错时谁归还回源名额) · [红绿证据](../T-20261130-B2-CACHING/summary.md) |

## 幂等写入的验证

新增的三个场景在修改存储代码前均因 `A committed idempotency record has no completed response.` 失败。修复后，完整模块 Release 测试 18 项通过，Reference.Web 按 `Idempot` 筛选的宿主测试 23 项通过。编译模型检查成功生成模型并重新编译使用方，两次构建均为 0 警告、0 错误。

```powershell
dotnet test MS.Microservice.Idempotency/MS.Microservice.Idempotency.slnx --no-restore -c Release
dotnet test test/MS.Microservice.Reference.Web.Tests --no-restore -c Release --filter "FullyQualifiedName~Idempot"
./build/validate-idempotency-compiled-model.ps1
```

上述事务回归使用 SQLite 的实际提交和新上下文查询。编译模型检查覆盖消费方的代码生成和构建；本次没有执行 PostgreSQL 故障切换。

## 其他模块的验收边界

Tasks 解决方案 38 项通过；RabbitMQ 单元测试 36 项通过；Caching 解决方案 25 项通过，1 项真实 Redis 用例因缺少连接跳过。RabbitMQ 用例调用了 RabbitMQ.Client 消费者的真实取消回调，并使用可控的连接和通道。Docker Engine 不可用，未运行真实 Broker 删除、重建队列的集成测试。任务超时测试直接观察定时器回调，没有触发真实宿主进程退出。

另外，用两个独立 L1 和共享 L2 验证了默认序列化器对 `string?` 和 `byte[]?` 的空值歧义。旧共享条目中，`null` 与空字符串或空数组可能具有相同的字节表示。更换共享序列化器还会影响直接使用 HybridCache 的其他客户端。本轮保留物理键与载荷格式，迁移所需条件和临时接入边界已记入[缓存设计说明](../../../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/design.md)。

## 合并后的 Release 测试

`e464ca5` 包含本批四个模块修复。运行 `dotnet test MS.Microservice.slnx --no-restore -c Release -m:1`，49 个测试项目共 3,952 项，**3,794 通过、0 失败、158 跳过**，退出码为 0。上面的模块与宿主用例包含在这次运行中。
