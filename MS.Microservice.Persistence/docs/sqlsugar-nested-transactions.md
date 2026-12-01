# 两个 SqlSugar 仓储如何共用一次提交

一个业务方法通过 `BaseContext<T>` 写入第 1 行，再调用使用 `SqlSugarDbContext<T>` 的内层服务写入第 2 行。两者由同一个 scoped SqlSugar 客户端提供连接。内层返回后，如果外层业务校验抛错，这两行都应随事务撤销。

## 为什么原先两行都留在库中

两种仓储的三个方法原先都直接转发到 `Db.Ado`。同一客户端已有活动事务时，再次调用 `BeginTranAsync` 会沿用它；内层的 `CommitTranAsync` 随即提交这笔物理事务。

```csharp
// 原先，每一层分别在开始、成功、失败时调用
await Db.Ado.BeginTranAsync();
await Db.Ado.CommitTranAsync();
await Db.Ado.RollbackTranAsync();
```

SQLite 复现中，内层返回时 `Db.Ado.Transaction` 已为空。即使外层随即抛错，数据库里仍有 2 行。另一条路径是内层回滚后，外层捕获异常并继续写入；后续 SQL 此时可能单独提交。

## 内层结束与物理提交

一次最外层 `BeginAsync` 先通过 ADO 开启物理事务，随后以实际的 `IDbTransaction` 为弱键登记嵌套深度。两个仓储对象只要使用同一个物理事务，就能识别同一笔工作。下一次开始只增加深度；不同事务各自登记。

`SqlSugarScope` 第一次解析 `Db.Ado` 时会为当前异步执行流选择 provider。如果在额外的 `async` 转发方法中首次解析，业务回调可能进入另一个没有事务的 provider。仓储的 `BeginAsync` 因此直接返回 `RepositoryTransaction.BeginAsync(() => Db.Ado)` 的任务。该方法先在调用方执行流中取出 ADO，再进入异步的 `BeginOrJoinAsync`。初始化异常仍通过返回的任务传递。回归测试特意让另一个连接建表，确保业务使用的是尚未预热的 `SqlSugarScope`。

```csharp
// RepositoryTransaction.FinishAsync 中两个仓储共用的判断
owner._rollbackOnly |= !commit;
if (owner._depth > 1)
{
    owner._depth--;
    return;
}
rejected = commit && owner._rollbackOnly;
```

下面以外层尝试提交为例。请注意内层的两条完成路径都停在 `RepositoryTransaction`，最终只有最外层的完成动作到达数据库。

```mermaid
sequenceDiagram
    participant O as 外层仓储
    participant I as 内层仓储
    participant R as RepositoryTransaction
    participant D as 数据库
    O->>R: BeginAsync
    R->>D: BeginTranAsync
    O->>I: 调用内层业务
    I->>R: BeginAsync，深度变为 2
    alt 内层成功
        I->>R: CommitAsync，深度回到 1
    else 内层失败
        I->>R: RollbackAsync，标记只能回滚，深度回到 1
    end
    O->>R: CommitAsync
    alt 每一层均成功
        R->>D: CommitTranAsync
    else 已标记只能回滚
        R->>D: RollbackTranAsync
        R-->>O: 报告事务失败
    end
```

抛出异常的内层工作单元会进入回滚路径。`UnitOfWorkResultAsync` 的失败结果和 `UnitOfWorkEitherAsync` 的 Left 也有相同作用。外层即使捕获内层异常或忽略失败结果，最终提交仍会回滚整笔写入；抛异常的入口得到 `InvalidOperationException`，值结果入口按各自的契约返回失败。直接回滚的外层则立即结束事务。物理事务结束时清除登记，之后由同一客户端开始的下一笔事务可正常提交。[仓储事务边界](../src/MS.Microservice.Persistence.SqlSugar/DbContext/RepositoryTransaction.cs) · [工作单元返回值与异常处理](../src/MS.Microservice.Persistence.SqlSugar/SqlSugarUnitOfWorkExtensions.cs)

手动调用 `CommitAsync` 报错时，数据库可能仍保留同一物理事务。例如 SQLite 在提交时发现延迟外键缺少父行，会报告约束错误，仍允许在这笔事务中补写父行。只要 `ado.Transaction` 仍指向原事务，仓储就保留所有权和原有的回滚标记。调用方可以继续修复并提交一笔原本允许提交的事务，也可以回滚；若 provider 已更换或清空事务，则清除旧登记。

## 调用方拥有的事务

若事务由调用方直接通过 `Db.Ado.BeginTranAsync` 创建，工作单元包装器会在执行业务回调前拒绝开始。包装器只在 `BeginAsync` 成功后才有回滚责任，这样调用方仍能选择提交或回滚原有写入。需要参加外部事务的代码可以直接调用仓储的数据方法。手工调用 `CommitAsync` 或 `RollbackAsync` 仍是显式的事务完成操作。

这个规则覆盖同一事务中顺序进入、逆序退出的仓储调用。跨连接写入、外部网络调用和多个并发工作流不共享这一事务边界。提交时连接中断后，业务仍需核对数据库中实际提交的结果。自定义 `ISqlSugarUnitOfWork` 的事务语义由其实现提供。[SQLite 与 PostgreSQL 验收](../../docs/validation/T-B6-SQLSUGAR/summary.md)
