# 业务回调清空 EF 跟踪器后，幂等响应如何落库

`ClaimAndExecuteAsync` 先把占位记录写入调用方的事务，然后运行写订单等业务回调。回调和幂等存储共用同一个 `DbContext`。因此，批量写入代码调用 `ChangeTracker.Clear()` 或关闭自动变更检测，也会影响已插入的幂等记录。

例如，在 SQLite 事务中插入业务行、保存、清空跟踪器，再返回 HTTP 响应。旧实现允许调用方成功提交该事务。换一个上下文重放相同请求时，数据库中能查到业务行和占位键，但响应正文、状态码和完成时间仍为空。此时 `FindResultAsync` 抛出 `InvalidOperationException`。

## 从写对象到更新已跟踪的记录

旧实现保留最初的 `record` 引用，在回调返回后直接给它赋值，然后调用 `SaveChangesAsync`。EF 只会为已跟踪并标记了变更的实体生成更新命令。清空跟踪器后，旧引用依然有效，给它赋值却不会生成 SQL。即使一直保持跟踪，关闭自动检测也会让普通属性赋值停留在内存中。

![业务回调之后的三种跟踪状态如何汇入一次响应更新](assets/response-completion.svg)

处理分为两步。第一步在回调结束后确认 EF 将使用哪个实体实例。

```csharp
var entry = context.Entry(record);
if (entry.State == EntityState.Detached)
{
    entry = context.Set<IdempotencyRecord>().Local.FindEntryUntyped([request.ScopeHash, request.KeyHash])
        ?? context.Attach(record);
    record = entry.Entity;
}
```

如果业务代码在清空后又查询了占位行，EF 已经跟踪同一主键的另一个实例。此时使用该实例。只有本地跟踪器中没有这项主键时，才重新附加先前已插入的对象。`Local.FindEntryUntyped` 查的是当前跟踪器，这个恢复步骤无需再次查询数据库。

第二步是在赋完响应字段后，显式检测这一条记录的变更。事务提交仍由外层业务代码负责。

```diff
 record.Body = response.CopyBody();
 record.CompletedAtUtcTicks = clock.GetUtcNow().UtcDateTime.Ticks;
+entry.DetectChanges();
 await context.SaveChangesAsync(cancellationToken);
```

当业务方关闭自动检测时，未标记修改的业务字段维持其既有保存语义。回归测试先把业务字段保存为 `saved`，再赋为 `unmarked`。提交后新上下文读到的业务值仍为 `saved`，同一请求同时可以重放原响应。[事务完成实现](../src/MS.Microservice.Idempotency.EFCore/EfCoreIdempotencyStore.cs) · [SQLite 回归测试](../test/MS.Microservice.Idempotency.EFCore.Tests/EfCoreIdempotencyStoreTests.cs)

## 已有数据

这项修改不涉及模型或迁移。历史上已经完整保存的响应可以照常重放；已经提交的残缺记录缺少原响应，重放仍会报错。处置残缺记录时，应先核实对应业务写入是否成功，直接删除键可能让同一请求再次执行业务操作。
