# 单实例任务执行与恢复

持久队列是数据库中的 Queued 任务。Coravel 每次只触发一个短 Tick，执行器读取到时任务并领取；实际处理独立运行，不占用 Coravel 调度回调直到结束。一次内存唤醒丢失不会丢失数据库任务，下次 Tick 仍能发现它。

## 注册与资源所有权

处理器以明确的名称和版本注册，白名单中保存固定的泛型反序列化和 DI 解析委托。用户参数不能选择 CLR 类型。注册同时固定 Queue、超时和 SafeToRetry；未知名称／版本或队列不匹配的任务会失败，不会动态激活代码。只有有效载荷反序列化成功后才解析处理器。

Queue 的 SemaphoreSlim 限制当前仍占用资源的执行数。Tick 先预留槽，再调用 TryStart；领取失败就释放。领取成功后在独立 DI scope 中运行处理器，进度和控制查询使用其他短 scope，避免并发访问业务 DbContext。槽保留到处理器返回、异步 scope 清理以及终态收敛结束；取消请求或超时都不能提前释放槽。终态存储故障期间仍占用原槽，待收敛数量因此受已有队列并发限制，不另建补偿队列。

每次执行的业务 CancellationToken 关联宿主停止和超时。独立观察任务按间隔查询当前 Attempt Token 的状态；数据库中取消、执行已结束或身份失效都会通知处理器停止。观察数据库失败也会取消工作，无法继续确认取消状态时不让处理器无限运行。

### 超时通知遇到抛异常的取消回调

例如，处理器用 `work.Token.Register(...)` 注册了一个关闭连接的回调。超时到达时，关闭操作可能抛出异常。旧实现让运行时把超时令牌直接链接到业务令牌。

```csharp
using var timeout = new CancellationTokenSource(handler.Timeout, _clock);
using var work = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, timeout.Token);
```

这样，关闭连接的回调是在触发超时的定时器调用栈里运行的。处理器的 `ExecuteAsync` 可能还在等待网络响应，它周围的 `catch` 接不到这个异常。现在执行器保留停机令牌的链接，并在超时通知边界观察 `work.Cancel()` 汇总的回调异常。

```csharp
using var work = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
using var timeoutRegistration = timeout.Token.Register(() =>
{
    try
    {
        work.Cancel();
    }
    catch (AggregateException error)
    {
        _logger.LogWarning(error, "A task cancellation callback failed during execution timeout.");
    }
});
```

超时时间可以早于资源释放时间。以下例子中队列容量为 1，宿主持续运行，任务没有收到用户取消请求。

| 时刻 | 第一个任务 | 同队列的下一个任务 |
| --- | --- | --- |
| 超时触发，关闭连接的回调抛错 | 业务令牌已取消，执行器记录警告 | 继续排队 |
| 处理器已返回，DI 作用域仍在异步释放 | 持久状态仍是 `Running` | 继续排队 |
| 资源释放并完成终态写入 | 本次尝试记为 `Failed / execution_timeout` | 后续 Tick 可以领取 |

这项处理只隔离取消回调的异常。回调若一直阻塞，或处理器忽略取消，任务仍可能长期占用队列容量。[执行器实现](../src/MS.Microservice.Tasks/JobExecutor.cs) · [回归验收](../../docs/validation/T-20261130-B2-TASKS/summary.md)

## 如何发布结束状态

处理器及其依赖全部结束后，执行器才发布终态。普通异常记 handler_failed，反序列化异常记 payload_invalid，超时记 execution_timeout；它们不会自动重试。非法结果引用也明确失败，不能把校验异常当成数据库暂时不可用而留下 Running。

持久取消请求优先于结束更新，所以正常完成或异常退出都可能最终成为 Cancelled。宿主停止另行记录旧 Attempt 为 Interrupted；注册为 SafeToRetry 且仍有次数的 Job 会原子重新排队，不安全的留在 Interrupted。工作忽略 CancellationToken 时，执行器继续等待，不能一边让旧执行工作一边释放容量重跑。

处理器及其 scope 结束后，执行器保存当时的超时、失败和结果判定，释放业务取消资源，再固定本次 Complete、Fail 或 Recover 操作。结束写入失败时只重试这个存储操作，不重新运行处理器；后来发生的超时或停机不改变已经固定的终态请求。取消与完成的先后仍由存储的原子更新裁定。

每次写入和核对都使用新 scope 和独立的 `StorageOperationTimeout`，不沿用已经取消的业务 Token。写入抛出异常或返回 false 后，执行器查询原 Attempt Token：Ended 只表示原执行已结束或失去所有权，不能据此宣称 Succeeded；仍为 Running、CancellationRequested 或查询也失败时继续等待并重试。数据库提交后响应丢失可以由这次核对结束收敛；原 token 失效后也不会覆盖后来领取的新执行。

宿主运行期间持续收敛，重试间隔从 `InitialFinalizationRetryDelay`（默认 1 秒）指数增加到 `MaximumFinalizationRetryDelay`（默认 30 秒）。配置要求 `25ms <= initial <= maximum <= 5min`。每次存储调用及其 scope 都必须结束后才发起下一次，存储实现需要遵守 CancellationToken；超时不会丢弃仍运行的写入再并行重试。重试日志提供未确认状态与下一次等待时间。

## 启动与停机

StartAsync 在允许 Tick 领取之前扫描遗留 Running 执行。每项恢复都验证原 Token，并通过存储原子结束和重排。只有白名单中明确 SafeToRetry 且队列一致的处理器可以重跑；取消和最大执行次数仍优先。该开关要求业务本身可以幂等重跑，不能让非幂等邮件或外部支付自动安全。

StopAsync 先停止领取并取消当前业务 Token，然后等待已领取任务结束。取消回调本身也可能阻塞，因此取消通知与后续执行等待都受宿主停止 Token 的期限约束。期限可以结束等待，但不能强制终止处理器或释放其容量；此时未完成记录留待恢复。业务处理器应尊重取消并等待其子任务，不能以启动未跟踪后台任务后立即返回的方式绕开容量约束。

停机取消终态重试的等待；已经开始的存储调用按自己的有限超时结束，随后停止下一轮。处理器因停机结束后的首次 Recover 仍会尝试独立写入。无法确认的状态保留在数据库中，遗留 Running 由下次启动恢复；内存里的结果不承诺跨进程保存，停机也不会把未知结果标成成功。

当前约定一个数据库由一个执行宿主运行。启动扫描不能与另一执行实例同时使用；多实例需要未来增加持久租约和执行归属，不能仅靠现有 Token 推断实例已失联。
