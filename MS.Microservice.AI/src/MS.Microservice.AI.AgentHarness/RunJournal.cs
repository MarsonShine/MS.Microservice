using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>负责在任务状态和存储记录之间转换，并检查版本是否一致。</summary>
internal sealed class RunJournal(IRunStore store, TimeProvider clock, TimeSpan retention)
{
    // 修改执行器、端口协议或检查点格式时更新版本，避免用新定义解释旧的待处理消息。
    private const string WorkflowVersion = "agent-v2/maf-1.29.0";

    // 快照过期后，请求号仍然保留，避免迟到的重复请求再次启动任务。
    internal async ValueTask<RunState> LoadAsync(RunKey key, CancellationToken token)
    {
        var row = await store.ReadAsync(key, token).ConfigureAwait(false);
        if (row is null || row.ExpiresAt <= clock.GetUtcNow())
        {
            throw new KeyNotFoundException("运行不存在或已超过保留期。");
        }

        if (row.WorkflowVersion != WorkflowVersion)
        {
            throw new InvalidDataException($"运行版本 {row.Version} 的工作流定义不匹配，当前要求 {WorkflowVersion}。");
        }

        var state = JsonSerializer.Deserialize<RunState>(row.Payload);
        if (state is null || state.Key != key || state.Version != row.Version ||
            state.Input is { } input && input.Version != state.InputVersion)
        {
            throw new InvalidDataException("运行快照与请求范围或版本不一致。");
        }

        var wait = row.Checkpoint is null ? null : JsonSerializer.Deserialize<ApprovalWait>(row.Checkpoint);
        if (WaitingFor(state)?.ApprovalId != wait?.ApprovalId || row.Checkpoint is not null && wait is null)
        {
            throw new InvalidDataException("审批检查点与运行状态不匹配。");
        }

        return state with
        {
            Wait = wait
        };
    }

    private static ApprovalRecord? WaitingFor(RunState state) =>
        !state.Loop.StopReason.HasValue && state.Pending is { Status: WriteStatus.WaitingApproval } action
            ? action.Approval ?? throw new InvalidDataException("待审批的操作缺少申请。")
            : null;

    // 保存后立刻重读，确认这一步仍由当前进程执行。期间若收到暂停请求或权限发生变化，由具体操作决定如何处理。
    internal async ValueTask<RunState?> TryClaimAsync(RunState claim, RunEventKind kind, CancellationToken token)
    {
        if (await TrySaveAsync(claim, kind, token).ConfigureAwait(false) is null)
        {
            return null;
        }

        var current = await LoadAsync(claim.Key, token).ConfigureAwait(false);
        return current.Owner == claim.Owner ? current : null;
    }

    // 版本冲突时返回 null。若存储抛出异常，这次提交可能已经成功，不能直接重做业务操作。
    internal async ValueTask<RunState?> TrySaveAsync(RunState state, RunEventKind kind,
        CancellationToken token, Execution? completed = null, bool? lookupDispatched = null)
    {
        ApprovalWait? wait = null;
        if (WaitingFor(state) is { } approval)
        {
            wait = state.Wait?.ApprovalId == approval.ApprovalId ? state.Wait :
                await ApprovalWorkflow.StartAsync(approval, token).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        var next = state with
        {
            Wait = wait,
            Version = checked(state.Version + 1)
        };
        var entry = next.CreateEvent(kind, now, completed ?? next.Owner, lookupDispatched);
        // 未完成的订单可能还要查证，快照的保留期从任务结束时才开始计算。
        var row = new StoredRun(next.Version, JsonSerializer.Serialize(next),
            next.Loop.StopReason.HasValue ? now + retention : null, WorkflowVersion,
            wait is null ? null : JsonSerializer.Serialize(wait));
        return await store.TryCommitAsync(next.Key, state.Version, row, entry, token).ConfigureAwait(false) ? next : null;
    }
}
