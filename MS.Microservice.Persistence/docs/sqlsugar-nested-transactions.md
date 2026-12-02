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

### 换成 ConcurrentDictionary 可以吗？

**可以。** 假设用静态 `ConcurrentDictionary<IDbTransaction, RepositoryTransaction>` 保存同样的层数和回滚标记，并指定 `ReferenceEqualityComparer.Instance`，让两个仓储只有拿到同一个事务对象 T 时才共用登记。只要最外层结束 T 时执行 `TryRemove`，前面订单和明细的例子也能正确回滚。当前实现同样在物理提交或回滚成功后立即调用 `Owned.Remove(current)`。

区别出现在**某条路径漏掉移除**时。假设调用方手动开始工作单元，随后直接释放客户端，没有再调用仓储的 `CommitAsync` 或 `RollbackAsync`。等客户端和业务代码都不再引用 T：

| 此时静态表里还留着 T 的登记 | 会发生什么 |
| --- | --- |
| `ConcurrentDictionary` | 字典对键 T 持有强引用。即使业务再也用不到它，T 和它的登记也会一直留在内存中，直到显式移除。 |
| `ConditionalWeakTable` | 表按对象身份识别 T，但使用弱键。当 T 在表外已不可达时，GC 可以回收 T 和相应的登记，无需另外扫描过期条目。 |

这里选择弱键，是因为层数和回滚标记只在 **T 仍被使用**时有意义。GC 只处理托管对象的寿命；数据库事务仍须由拥有它的代码提交、回滚或释放。反过来，如果提交报错而 `ado.Transaction` 仍指向 T，就必须保留登记，让调用方能在原事务中修正或回滚。[登记与释放实现](../src/MS.Microservice.Persistence.SqlSugar/DbContext/RepositoryTransaction.cs)

`ConcurrentDictionary` 的线程安全保证覆盖字典的增删和查找。取出 `owner` 以后，`owner._depth++` 和随后的数据库提交不会因此变成一个原子操作。本文讨论的是同一事务中顺序进入、逆序退出的工作单元；如果始终只有最外层管理事务，原来的三个 ADO 转发方法就足够了。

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
