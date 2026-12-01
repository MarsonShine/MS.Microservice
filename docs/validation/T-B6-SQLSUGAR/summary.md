# SqlSugar 嵌套事务验收

2026-12-01 在 Windows、.NET SDK 11.0.100 和 SqlSugarCore 5.1.4.211-preview10 下验证，基线为 `b23605a`。[关键代码与事务时序](../../../MS.Microservice.Persistence/docs/sqlsugar-nested-transactions.md)

| 场景 | 观察结果 |
| --- | --- |
| 基线，两个真实仓储共享 SQLite 客户端 | 外层插入第 1 行，内层插入第 2 行。内层成功后 ADO 事务已关闭；外层抛错回滚后，数据库中仍有 2 行 |
| 修复后，SQLite 的 SqlSugarClient 和 SqlSugarScope | 同样的外层回滚均留下 0 行。再次执行成功时内层返回后事务仍在，最外层提交后有 2 行 |
| 内层抛异常、返回 Result 失败或 Either 左值，外层继续写入 | 外层提交失败，3 行全部回滚。复用同一客户端的新事务成功写入第 4 行 |
| 调用方已主动开启事务 | 包装器拒绝开始，业务委托未执行，原事务保持可用。用抛异常和结果值两种入口均可由调用方自行回滚 |
| 首次在异步业务中使用 SqlSugarScope | 中间版本在额外的 async 转发方法中首次解析 ADO，SQLite 的业务回调在 Task.Yield 后发现事务为空；PostgreSQL 的独立连接也能提前看到写入。修复后 SQLite 和 PostgreSQL 均保持同一事务 |
| SQLite 手动提交命中延迟外键 | COMMIT 报 SQLite 错误 19，物理事务仍在。曾无条件清理登记的版本会把这笔事务误认成外部事务，两种恢复用例均失败。修复后内层仓储可补写父行，再手动提交保留父子各一行，或手动回滚保留 0 行 |
| PostgreSQL 15.18，真实 SqlSugarScope 与独立观察连接 | 内层成功返回时独立连接可见行数为 0。外层抛错后仍为 0；成功提交后可见 2 行，两行的 PostgreSQL xmin 相同，与外层捕获的事务号一致 |

```powershell
# 基线代码加首批 6 个 SQLite 回归实例
dotnet test MS.Microservice.Persistence/test/MS.Microservice.Persistence.SqlSugar.Tests -c Release -p:NuGetAudit=false --filter FullyQualifiedName~NestedTransactionTests
# 修复后完整方案
dotnet test MS.Microservice.Persistence/MS.Microservice.Persistence.slnx -c Release -p:NuGetAudit=false --verbosity minimal
```

基线 6 项均失败。最终完整方案通过 56 项，其中 SqlSugar 30、EFCore 26，失败与跳过均为 0。PostgreSQL 在两个独立测试库重复验证了上表的正常提交、外层回滚和原生事务所有权，成功写入的事务号分别为 778、783。延迟外键提交失败后的恢复专门在 SQLite 验证；未测试提交期间断网或其他数据库提供程序。[SQLite 回归用例](../../../MS.Microservice.Persistence/test/MS.Microservice.Persistence.SqlSugar.Tests/NestedTransactionTests.cs)
