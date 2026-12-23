using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>序列化和版本检查集中在这里，存储适配器不用理解领域数据。</summary>
internal sealed class RunJournal(IRunStore store, TimeProvider clock, TimeSpan retention)
{
    // 只恢复仍在保留期内且与存储行一致的快照。过期后仍保留的请求键不能用于重新启动。
    internal async ValueTask<RunState> LoadAsync(RunKey key, CancellationToken token)
    {
        var row = await store.ReadAsync(key, token).ConfigureAwait(false);
        if (row is null || row.ExpiresAt <= clock.GetUtcNow())
        {
            throw new KeyNotFoundException("运行不存在或已超过保留期。");
        }

        var state = JsonSerializer.Deserialize<RunState>(row.Payload);
        if (state is null || state.Key != key || state.Version != row.Version ||
            state.Input is { } input && input.Version != state.InputVersion)
        {
            throw new InvalidDataException("运行快照与请求范围或版本不一致。");
        }

        return state;
    }

    // 保存后的版本可能已收到控制请求。重读后只核对执行归属，让各动作按自己的规则处理暂停和撤权。
    internal async ValueTask<RunState?> TryClaimAsync(RunState claim, RunEventKind kind, CancellationToken token)
    {
        if (await TrySaveAsync(claim, kind, token).ConfigureAwait(false) is null)
        {
            return null;
        }

        var current = await LoadAsync(claim.Key, token).ConfigureAwait(false);
        return current.Owner == claim.Owner ? current : null;
    }

    // 存储拒绝旧版本时返回 null。异常意味着提交结果可能未知，不能在这里重做业务调用。
    internal async ValueTask<RunState?> TrySaveAsync(RunState state, RunEventKind kind,
        CancellationToken token, Execution? completed = null, bool? lookupDispatched = null)
    {
        var now = clock.GetUtcNow();
        var next = state with
        {
            Version = checked(state.Version + 1)
        };
        var entry = next.CreateEvent(kind, now, completed ?? next.Owner, lookupDispatched);
        // 未完成的动作仍可能需要核对。只有运行结束后才开始计算恢复资料的保留期。
        var row = new StoredRun(next.Version, JsonSerializer.Serialize(next),
            next.Loop.StopReason.HasValue ? now + retention : null);
        return await store.TryCommitAsync(next.Key, state.Version, row, entry, token).ConfigureAwait(false) ? next : null;
    }
}
