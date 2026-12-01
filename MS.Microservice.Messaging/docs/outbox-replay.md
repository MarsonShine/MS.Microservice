# Outbox 死信在什么条件下能重放

运维先用 `IFailedMessageOperations.ListAsync` 获取失败标识，再把标识传给 `ReplayAsync`。设一条 `profile.changed` 消息以版本 2 进入 Outbox，但当前应用只注册了版本 1。原发布器会在发给 transport 之前拒绝反序列化，并记录死信。Reference 的运维端点将重排成功映射为 HTTP 202，记录不存在映射为 404，当前状态或契约无法重放映射为 409。[运维端点](../../samples/Reference/MS.Microservice.Reference.Web/ProfileEndpoints.cs) · [发布器](../src/MS.Microservice.Messaging.SelfManaged.EFCore/SelfManagedPublisher.cs)

## 接受重排前先验证原事件

旧的 Outbox 重放只检查 Id 和死信状态。即便版本 2 仍然没有注册，这次更新也会把尝试次数归零、清除失败原因并返回成功。发布器下一轮才再次发现同一个错误，运维看到的上一次失败记录已经被新的失败取代。

```csharp
// 旧版选择可重排的记录
Entries.Where(x => x.Id == id && x.State == OutboxState.DeadLettered)
```

现在只有命中指定 Outbox 死信的请求才读取原始信封和正文。Inbox 与 Outbox 重放共用 `CanReplay`，它调用与发布器相同的 `MessageContractRegistry.Deserialize`，校验契约名和版本、JSON、元数据，以及正文与信封中的 Id 和 UTC 发生时间。契约异常直接返回 `InvalidState`，保留数据库中的死信、尝试次数、错误码、失败时间和下次尝试时间。

```csharp
if (!CanReplay(failure.ToMessage()))
{
    return ReplayResult.InvalidState;
}
if (await outbox.ResetDeadLetterAsync(failure, cancellationToken))
{
    return ReplayResult.Accepted;
}
```

![运维读取指定死信，契约无效则保留原诊断；契约有效且数据库条件更新命中一行时进入 Pending。](assets/outbox-replay.svg)

验证通过后，更新语句再次匹配 Id、`DeadLettered` 状态、本次失败的时间、次数和错误码，以及刚验证的契约、正文、事件时间和关联元数据。两个请求都读到了同一份死信时，第一个成功更新的请求将状态改为 `Pending`，第二个请求的更新行数为零。若运维在这段间隔修改了正文，数据库比较发现差异也会拒绝这次更新。条件比较采用宿主数据库的列相等语义；使用自定义字符串排序规则时，应按实际提供程序核对并发修复流程。[管理接口](../src/MS.Microservice.Messaging.SelfManaged.EFCore/SelfManagedFailedMessageOperations.cs) · [条件更新](../src/MS.Microservice.Messaging.SelfManaged.EFCore/OutboxStore.cs)

HTTP 202 表示原 Id 已安排重新发布。实际发送仍需经过发布器、传输及确认，之后的路由或网络故障依然会进入相应的重试流程。失败列表继续只读取摘要；重放单条记录才承担正文反序列化和条件比较的成本。[SQLite 拒绝、修复与并发回归验收](../../docs/validation/T-B5-SELFMANAGED/summary.md)
