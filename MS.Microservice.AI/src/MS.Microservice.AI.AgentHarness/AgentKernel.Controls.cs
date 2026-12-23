using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    /// <summary>已经发出的调用可保存结果，之后停止调度。</summary>
    public Task<RunSnapshot> PauseAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.PauseRequested, null, token);

    public Task<RunSnapshot> ResumeAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.Resumed, null, token);

    /// <summary>停止后续动作。宿主退出请取消调用方的令牌，只有业务明确放弃任务时才使用此入口。</summary>
    public Task<RunSnapshot> CancelAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.CancelRequested, null, token);

    /// <summary>宿主确认原执行者已退出后，按原执行标识解除占用。中断前预留的额度仍计入预算。</summary>
    public Task<RunSnapshot> RecoverAsync(string requestId, long expectedVersion, Guid executionId,
        CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.Interrupted, executionId, token);

    private async Task<RunSnapshot> ControlAsync(string requestId, long expectedVersion, RunEventKind kind,
        Guid? executionId, CancellationToken token)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (state.Version != expectedVersion || state.Loop.StopReason.HasValue || !profile.Matches(state.Profile))
        {
            return Snapshot(state);
        }

        RunState? next = kind switch
        {
            RunEventKind.PauseRequested when state.Status is RunStatus.Running or RunStatus.Executing
                or RunStatus.WaitingExternal or RunStatus.NeedsReconciliation
                && !state.Paused && !state.CancelRequested =>
                state with
                {
                    Paused = true
                },
            RunEventKind.Resumed when state.Status == RunStatus.Paused =>
                state.Loop.Deadline <= clock.GetUtcNow()
                    ? state.Finish(state.Loop.Stop(AgentStopReason.DeadlineReached))
                    : state with
                    {
                        Paused = false
                    },
            RunEventKind.CancelRequested when !state.CancelRequested =>
                state.Owner is null && !state.NeedsEvidence ? state.Finish(state.Loop.Stop(AgentStopReason.Cancelled)) :
                    state with
                    {
                        CancelRequested = true
                    },
            RunEventKind.Interrupted when state.Owner is not null && state.Owner.Id == executionId =>
                state.Interrupt(),
            _ => null
        };

        if (next is null)
        {
            return Snapshot(state);
        }

        var saved = await journal.TrySaveAsync(next, kind, token, state.Owner).ConfigureAwait(false);
        return Snapshot(saved ?? await LoadAsync(requestId, token).ConfigureAwait(false));
    }
}
