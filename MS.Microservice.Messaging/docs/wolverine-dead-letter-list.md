# Wolverine 死信列表如何计算条数

运维人员查看 `GET /api/operations/messages/failures?limit=1` 时，希望看到下一条仍可处理的失败消息。Wolverine 在不同队列各保存一条失败投递，同一消息可能出现两次。请求重放成功后，原生存储先把对应行的 `replayable` 设为真，后台代理随后才处理它们。

假设最先排到的消息 A 已申请重放，B 在两个目的地失败，C 在一个目的地失败。旧版先从原生查询取一行。

```csharp
var result = await runtime.Storage.DeadLetters.QueryAsync(
    new DeadLetterEnvelopeQuery { PageSize = limit }, cancellationToken);
var groups = result.Envelopes.Where(x => !x.Replayable).GroupBy(x => x.Id);
```

取到 A 之后再过滤，页面便会显示为空，B 和 C 都没有机会进入结果。现在先选仍待处理的投递，再按 Id 合并，最后应用上限。同一批数据，`limit = 1` 时应返回 B，`limit = 2` 时应返回 B 和 C。

```mermaid
flowchart TD
    A["原生投递记录：A、B、B、C"] -->|"replayable 为 false"| B["待处理投递：B、B、C"]
    B -->|"按消息 Id 合并"| C["B：两个目的地；C：一个目的地"]
    C -->|"按顺序取 limit = 2"| D["运维列表：B、C"]
```

这一步由一条 PostgreSQL 查询完成。查询从 Wolverine 注册的消息数据库取得数据源和 schema，按标识符规则引用 schema，并使用当前 Wolverine 版本公开的表名和列名。下面的节选显示上限所在的位置。

```sql
SELECT id, message_type,
       CASE WHEN destinations = 1 THEN received_at END, exception_type
FROM (
    SELECT DISTINCT ON (id) id, message_type, received_at, exception_type, execution_time,
           count(*) OVER (PARTITION BY id) AS destinations
    FROM wolverine.wolverine_dead_letters
    WHERE replayable IS FALSE
    ORDER BY id, execution_time NULLS LAST, received_at
) AS pending
ORDER BY execution_time NULLS LAST, id
LIMIT @limit
```

对同一 Id，查询先取执行时间最早的投递作为摘要；时间相同时按目的地选定同一行，契约名和异常类型都来自这行。独立消息按执行时间、Id 排序，未排定执行时间的放在后面。`execution_time` 是 Wolverine 的调度时间，无法证明何时发生失败，返回的 `FailedAtUtc` 仍为 `null`。

只剩一个待处理目的地时，`Consumer` 是原生接收地址；有多个时为 `null`。已退出契约注册表的消息保留原生别名，版本记为 0；原生记录没有异常类型时错误码为 `unknown`。`limit` 允许 1–1000，每次最多传回 `limit` 条摘要，不读取信封正文或异常详情。数据库可能需要检查更多行才能完成分组和排序。

## 从列表请求重放

原生 Inbox 允许写入没有异常对象的死信。旧版 `ReplayAsync` 使用 `DeadLetters.QueryAsync` 检查状态，它在构造信封时会尝试把空的异常类型读成字符串。运维人员点击这条记录的重放操作，即使契约仍有效，也会收到读取异常。

现在预检按逻辑 Id 汇总同一消息的全部目的地，只读取重放标志和契约别名。

```sql
SELECT bool_or(replayable IS FALSE) AND bool_and(message_type = ANY(@aliases))
FROM wolverine.wolverine_dead_letters
WHERE id = @id
```

没有匹配行时结果为 `NULL`，运维接口返回 `NotFound`。所有投递都已申请重放，或有任一契约未注册，结果为假，返回 `InvalidState`。结果为真时，适配器调用原生 `DeadLetters.ReplayAsync` 标记这个 Id，并返回 `Accepted`。是否附带异常说明不影响资格。预检和原生置位是两次操作，并发请求都可能被接受；后台实际重新投递仍由 Wolverine 负责。

两项只读查询均依赖适配器固定的 Wolverine 5.31.0 PostgreSQL 表结构。升级时应复跑默认和自定义 schema 的实库用例。[列表与重放实现](../src/MS.Microservice.Messaging.Wolverine/WolverineFailedMessageOperations.cs) · [实库验收](../../docs/validation/T-B6-WOLVERINE/summary.md)
