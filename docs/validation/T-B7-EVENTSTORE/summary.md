# Lab 事件存储追加失败后的跟踪状态验收

2026-12-01 在 Windows、.NET SDK 11.0.100 上验证，基线为 `bfa72a5`。测试经实际 `PostgresEventStore.AppendToStreamAsync` 追加，再用独立的 EF 上下文读取持久化结果。[写入顺序与失败分支](../../Event-Sourcing-Order-Controller-Example.md#追加失败后复用同一上下文)

| 场景 | 基线 | 修复后 |
| --- | --- | --- |
| SQLite 触发器拒绝 A 的第 2 条 INSERT，撤除触发器后用原上下文写 B | A 最初回滚，随后 A 的两条旧事件与 B 一起入库 | A 为 0 条，B 为 1 条且版本为 1，先前已跟踪的独立事件仍是原对象 |
| EF 跟踪本批第 2 条时抛错，或在此处发出取消使保存提前退出 | 本地集合里有 3 条：调用方原有的一条，加本批两条 | 只保留调用方原有的 Added 对象，数据库为空，异常或取消照常返回 |
| 存储已保存，在物理提交之前或之后注入异常 | 两种时机都有本批 Unchanged 对象残留 | 本批对象已分离，下一条流可正常追加。提交前故障的原流为 0 条，提交后丢确认的原流为 1 条 |
| PostgreSQL 15.18，两次追加均读到相同期望版本 0 后竞争唯一索引 | 首次 1 胜 1 败，失败上下文残留 1 条，写另一条流再次发生并发异常，第二条流为 0 条 | 仍有 1 个赢家和 1 个真实索引冲突，失败上下文残留 0 条，同一上下文成功写入第二条流，两条流各有 1 个版本 1 事件 |

PostgreSQL 使用独立测试库中的两个 Npgsql 连接。保存前屏障保证双方都通过版本前置检查；败方抛出 `EventStoreConcurrencyException`，内层为数据库 SQLSTATE 23505，约束为 `IX_event_store_StreamId_Version`。在基线上观察到故障，在修复后两个独立测试库复验均通过。提交确认丢失的情况由 SQLite 的 EF 事务拦截器控制时序，未在 PostgreSQL 上切断网络。

```powershell
dotnet test test/MS.Microservice.Lab.Tests -c Release --no-restore --filter "FullyQualifiedName~EventSourcing|FullyQualifiedName~BaselineMigrationTests"
dotnet test test/MS.Microservice.Lab.Tests -c Release --no-build
```

新增的 5 个 SQLite 回归实例在基线全部失败。修复后事件溯源与迁移测试通过 38 项，完整 Lab Release 测试通过 433 项、失败 0 项、按环境条件跳过 15 项。[追加、投影和事务回归用例](../../../test/MS.Microservice.Lab.Tests/Infrastructure/EventSourcing/OrderReadModelProjectorPersistenceTests.cs)
