# Redis 就绪探针

Lab 曾有一个名为 `RedisHealthCheck` 的类，但它只读取配置，任何时候都返回 `Healthy`，也没有注册到就绪检查。这样的结果不能证明 Redis 可用。当前 Reference 没有 Redis 依赖，Lab 使用的是内存缓存，因此两者都不会默认注册 Redis 探针。

需要 Redis 的宿主可单独引用本项目，并把业务使用的 `IConnectionMultiplexer` 注册到依赖注入后，显式调用 `AddRedisHealthCheck()`：

```csharp
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(redisConnectionString));
builder.Services.AddPlatformHealthChecks()
    .AddRedisHealthCheck();
```

这段接入代码只适用于业务也使用这个共享连接的宿主。检查不会自己创建第二条连接。若应用只注册了 `IDistributedCache`，还需要确认它使用的 Redis 客户端怎样与探针共享连接；不要因为配置里有 Redis 地址就假设探针已经接入。

注册后，探针带 `ready` 标签，默认名称为 `redis`，五秒内用现有连接执行一次 `PING`。成功返回 `Healthy`；缺少客户端、连接构造失败或 `PING` 失败返回 `Unhealthy`。它不参与 `/health/live`。结果描述固定为 `Redis PING failed.`，不会把异常中的连接串写进健康结果。只有实际使用 Redis，且故障会使实例无法服务时，才把它注册为就绪依赖。

## 首次连接也计入五秒期限

上例采用延迟初始化。第一次解析 `IConnectionMultiplexer` 时，`ConnectionMultiplexer.Connect` 可能等待网络。旧版将取消令牌交给下面这行代码末尾的 `WaitAsync`。C# 会先执行同步的 `_getConnection()`，等连接工厂返回后才有可等待的 PING 任务。

```csharp
await _getConnection().GetDatabase().PingAsync().WaitAsync(cancellationToken);
```

现在 `AddRedisHealthCheck()` 给同一宿主的 Redis 健康检查共享一次在途探测。下列关键代码在锁内决定是否启动 `ProbeAsync`，锁外的每个请求使用自己的取消令牌等待。

```csharp
if (_inFlight is null || _inFlight.IsCompleted)
{
    _inFlight = Task.Run(ProbeAsync);
}
probe = _inFlight;
// 退出锁后
var result = await probe.WaitAsync(cancellationToken).ConfigureAwait(false);
cancellationToken.ThrowIfCancellationRequested();
```

例如，一个宿主的首次连接耗时六秒，随后 PING 立即成功。此时旧版与当前版本会给出不同的第一次就绪结果。

| 时间 | 旧版请求 | 当前请求和后台探测 |
| --- | --- | --- |
| 第 0 秒 | 在请求里同步解析连接 | 后台解析连接，请求等待在途探测 |
| 第 5 秒 | 连接工厂尚未返回，请求仍在等待 | 健康服务报告 `Unhealthy`，后台继续等待连接 |
| 第 6 秒 | 已完成的 PING 可能使这次请求返回 `Healthy` | 后台完成 PING 并释放自己的作用域。下一次请求会重新探测 |

并发到达的请求共用同一个在途结果。一个请求取消等待后，其他请求仍可等到同一次结果。探测工作在自己的 DI 作用域内解析并使用连接，直到 PING 完成再释放作用域；宿主注册的单例连接仍由宿主管理。如果连接工厂抛错或 PING 失败，这次返回脱敏的失败结果，下一次请求会重新尝试。

同步连接工厂和 Redis 的 `PingAsync` 没有可供探针传入的取消令牌。五秒约束健康请求的等待时间。若底层操作一直不结束，后续请求会各自在截止时间返回，后台仍只有一次探测。请按部署环境配置 Redis 的连接和命令超时。[探针实现](RedisHealthChecks.cs)

模块测试使用可控的连接工厂和 PING 任务，覆盖正常及失败 PING、缺少注册、首次连接超时、调用取消、作用域释放和失败后恢复。真实 Redis、TLS、认证及故障切换仍需在接入的应用中验证。[回归验收记录](../../docs/validation/T-20261130-REDIS/summary.md)
