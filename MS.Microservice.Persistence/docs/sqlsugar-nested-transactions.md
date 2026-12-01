# 同一个请求里，谁来提交 SqlSugar 事务？

**如果一次操作只有最外层调用 `BeginAsync`、`CommitAsync` 和 `RollbackAsync`，原先的三个转发方法就够用。** 比如下单时，外层开启事务，订单仓储插入订单，明细仓储插入明细，最后由外层统一提交。只要两次写入使用同一笔事务，任何一步失败，外层都可以一起回滚。

那为什么还会出错？关键在于明细服务可能既能被下单流程调用，也能被单独调用。为了让它独立运行时也有事务，它自己也包了一层 `UnitOfWorkAsync`。这样，同一个请求里就有**两层都打算在自己成功返回时提交**。

## Scoped 的客户端，什么时候有事务？

本仓库的 `AddSqlSugarClient<TClient>` 把客户端注册为 `Scoped`。在通常的 HTTP 请求中，两处解析同一个注册会得到同一个客户端。DI 复用这个对象，但不会在请求开始时自动调用 `BeginTranAsync`，也不会等到请求结束才允许提交。[客户端的 DI 注册](../src/MS.Microservice.Persistence.SqlSugar/Microsoft/Extensions/DependencyInjection/SqlSugarPersistenceServiceCollectionExtensions.cs)

因此，同一个客户端可以在同一次请求里先没有事务，再有事务，最后又没有事务。对当前的 ADO provider 来说，`Db.Ado.Transaction != null` 只说明**此刻有活动事务**。外层和内层看到的甚至可以是同一个事务对象，但这个对象并不记录业务代码已经进入了几层 `UnitOfWorkAsync`。

## 为什么原先两行都留在库中

以下用订单和明细表示两次写入。回归测试中用两个仓储向同一张测试表各插入一行，事务的调用顺序相同。

```csharp
await orders.UnitOfWorkAsync(async () =>
{
    await orders.AddAsync(order);
    await details.UnitOfWorkAsync(() => details.AddAsync(line));
    throw new InvalidOperationException("外层校验失败");
});
```

注意明细仓储的调用方式。如果直接写 `await details.AddAsync(line)`，明细仓储只执行 INSERT，不会提交。多包一层 `UnitOfWorkAsync` 以后，包装器会在明细写入成功时自动调用一次 `CommitAsync`。[工作单元包装器](../src/MS.Microservice.Persistence.SqlSugar/SqlSugarUnitOfWorkExtensions.cs)

假设进入请求时还没有事务，用 **T** 表示外层开启的那一笔物理事务：

| 请求中的时刻 | 原实现的 `Db.Ado.Transaction` 与动作 | 修复后的动作 |
| --- | --- | --- |
| 已解析 scoped 客户端，还没调用 Begin | `null` | 同样为 `null` |
| 外层 Begin，插入订单 | 开启 T，订单写入 T | 开启 T，记录当前有 1 层 |
| 内层 Begin，插入明细 | 仍是 T，明细也写入 T | 加入 T，层数变为 2 |
| 内层成功，包装器调用 Commit | 直接调用 `Db.Ado.CommitTranAsync()`。**订单和明细一起提交，事务变为 `null`** | 只把层数从 2 减到 1，**T 仍然活动** |
| 外层校验失败，包装器调用 Rollback | 已经没有可回滚的事务，库中留下 **2 行** | 调用 `Db.Ado.RollbackTranAsync()`，库中留下 **0 行** |

请求从头到尾都没有结束，客户端也没有换。差异就发生在**内层成功返回的那一刻**。SQLite 复现了旧实现提前提交的两行数据。修复后，在 PostgreSQL 15.18 上用另一个连接观察：内层返回时可见 0 行，外层回滚后仍是 0 行；改为外层提交，才一次看到同一事务写入的 2 行。[SQLite 与 PostgreSQL 验收](../../docs/validation/T-B6-SQLSUGAR/summary.md)

## 为什么用 static ConditionalWeakTable

现在每次 Begin 先问两个问题：ADO 里有没有活动事务？如果有，这笔事务是不是本仓储工作单元开启的？第二个问题以及“还有几层未退出”需要额外的状态。实现把状态挂在**实际的事务对象**上：

```csharp
private static readonly ConditionalWeakTable<IDbTransaction, RepositoryTransaction> Owned = new();
private int _depth = 1;
private bool _rollbackOnly;
```

- **为什么用事务作键？** 订单仓储和明细仓储是不同对象，但它们手里的 T 是同一个对象。以 T 查表，两者就能看到同一份层数；即使同一请求稍后又开启另一笔事务，新事务也有自己的记录。
- **为什么是 `static`？** 两类仓储都能找到这张表。如果把层数分别放在各自的仓储实例里，明细仓储就看不到订单仓储已经开始了工作。静态的是表，每笔事务的层数和回滚标记都单独保存。
- **为什么用弱键？** 正常提交或回滚时，代码会主动移除登记。弱键额外保证静态表本身不会把已经没有其他引用的事务对象一直留在内存里。真正执行提交、回滚的仍是 ADO。[登记与释放实现](../src/MS.Microservice.Persistence.SqlSugar/DbContext/RepositoryTransaction.cs)

这张表是现有仓储用来**协调嵌套调用**的一种实现。业务如果能始终约定“只有最外层管理事务，内层只读写数据”，就不需要计算嵌套层数。

## 如果失败的是内层呢？

假设明细写入失败，订单服务捕获了异常，仍然走到外层的 `CommitAsync`。这时只记录层数还不够，否则可能提交一张没有明细的订单。内层回滚时会把 T 的 `_rollbackOnly` 设为 `true`。外层最后尝试提交时，工作单元看到标记就执行物理回滚，并报告失败。内层返回 `Result` 失败或 `Either.Left` 时也遵循这一规则。[嵌套失败与重试测试](../test/MS.Microservice.Persistence.SqlSugar.Tests/NestedTransactionTests.cs)

<details markdown="1">
<summary>查看内层成功、失败时的完整调用顺序</summary>

图中只有最外层退出时才会向数据库发出最终的提交或回滚。手机上可以左右滑动查看。

<div markdown="1" role="region" tabindex="0" aria-label="仓储事务调用时序" style="max-width:100%; overflow-x:auto">
<div markdown="1" style="min-width:650px">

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

</div>
</div>

</details>

## 三个使用边界

- **事务由业务代码手动开启。** 如果先直接调用 `Db.Ado.BeginTranAsync()`，T 不在工作单元的登记表里。此时直接调用仓储的读写方法即可，最终由开启它的代码提交或回滚。再套仓储的 `UnitOfWorkAsync` 会在执行业务回调前被拒绝，已有事务仍归调用方。手动调用仓储的 `CommitAsync` 或 `RollbackAsync` 仍是显式结束事务的操作。
- **手动提交本身失败。** 例如 SQLite 在提交时发现延迟外键缺少父行。如果 `ado.Transaction` 仍指向 T，登记和回滚标记会保留。对于原本允许提交的事务，调用方可以在同一事务补齐父行后再提交，也可以回滚。若提交时断线，仍需核对数据库实际结果。
- **异步调用与并发。** `SqlSugarScope` 首次解析 `Db.Ado` 时会为当前异步执行流选择 provider。因此仓储在调用方的执行流中先取 ADO，再异步开始事务。上面的层数规则要求同一物理事务内的调用顺序进入、逆序退出。需要并行工作的调用方应各自使用独立事务。自定义 `ISqlSugarUnitOfWork` 以其自身实现为准。
