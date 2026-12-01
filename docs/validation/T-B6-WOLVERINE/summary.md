# Wolverine 原生死信列表验收

基线 `b23605a`。Windows，.NET SDK 11.0.100，Wolverine 5.31.0，PostgreSQL 15.18。

## 实库负对照和复验

测试通过 `UseWolverineMessaging` 构建宿主，使用 Wolverine 生成的原生 PostgreSQL DDL 建表，并用原生 Inbox 写入失败信封。A 有一条投递，B 在两个目的地各有一条，C 有一条。先通过运维接口请求重放 A。宿主后台代理未启动，A 的投递仍在库中，已标记为可重放。B、C 的执行时间相同，B 的 Id 排在 C 之前。

| 输入或动作 | 实际结果 |
| --- | --- |
| 在旧版查询 `ListAsync(1)` | 实库 `b6_wolverine_0b94415ee436` 返回空集合，`Assert.Single` 失败 |
| 修改后查询 `ListAsync(1)` | 返回 B。其两个尚待处理的目的地合并，`Consumer` 为空 |
| 修改后查询 `ListAsync(2)` | 按 B、C 的顺序返回。C 保留唯一接收地址，B 的异常类型取自选定的同一条投递 |
| 通过返回的失败标识重放 B | 原生重放被接受，再查只剩 C |
| 未排期的未知契约、缺失异常类型 | 排在有执行时间的记录之后。保留别名，版本为 0，错误码为 `unknown` |
| 调用方已取消 | 抛出取消异常 |

另用从列表取得的 `FailureId` 请求重放。原生 Inbox 合法保存一条没有异常对象的记录时，旧预检在数据库 `b6_wolverine_7c5539be190f` 的 `ReadDeadLetterAsync` 中抛出了 `InvalidCastException: Column 'exception_type' is null.`，未返回运维结果。

改后，已注册契约且没有异常对象的记录第一次返回 `Accepted`，再次请求返回 `InvalidState`。未知契约、同一消息在不同目的地混有已知和未知契约时均返回 `InvalidState`，不存在的 Id 返回 `NotFound`。

最终断言在独立数据库 `b6_wolverine_325753892f50`（默认 schema `wolverine`）和 `b6_wolverine_952ad6cbbaf4`（自定义 `ops_inbox`）分别通过。单独的 PostgreSQL 复验驱动同一组测试断言，没有发送 RabbitMQ 消息。[实库测试](../../../MS.Microservice.Messaging/test/MS.Microservice.Messaging.IntegrationTests/WolverineDeadLetterListingTests.cs)

## 解决方案测试

```powershell
dotnet restore MS.Microservice.Messaging/MS.Microservice.Messaging.slnx --configfile nuget.config
dotnet test MS.Microservice.Messaging/MS.Microservice.Messaging.slnx -c Release --no-restore
```

完整 Release 通过 167 项，失败 0。分项为 Abstractions 44、RabbitMQ 36、SelfManaged 60、Wolverine 22、IntegrationTests 本地用例 5。默认运行跳过 13 个需外部依赖的集成测试条目。新增用例已单独用上述两个 PostgreSQL 数据库执行；本机未运行依赖 Docker 和 RabbitMQ 的剩余故障恢复矩阵。

MkDocs 严格构建通过。使用 Edge 打开实际生成的页面，在 1100 px 和 390 px 宽度检查了 Mermaid 图。图中四个节点由三条向下箭头连接，标签均在 SVG 边界内。

该读取投影只约束返回的数据量，未测大规模生产积压下的查询延迟。原生信封和消息重放仍由 Wolverine 管理。[关键代码和列表语义](../../../MS.Microservice.Messaging/docs/wolverine-dead-letter-list.md)
