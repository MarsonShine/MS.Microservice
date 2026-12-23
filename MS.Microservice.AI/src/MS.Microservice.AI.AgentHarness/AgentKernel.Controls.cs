using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    /// <summary>已经发出的调用可保存结果，之后停止调度。</summary>
    public Task<RunSnapshot> PauseAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.PauseRequested, null, token);

    /// <summary>恢复普通暂停并沿用原期限。审批、未决写入和执行占用仍需各自的处理入口。</summary>
    public Task<RunSnapshot> ResumeAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.Resumed, null, token);

    /// <summary>停止后续动作。宿主退出请取消调用方的令牌，只有业务明确放弃任务时才使用此入口。</summary>
    public Task<RunSnapshot> CancelAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.CancelRequested, null, token);

    /// <summary>宿主确认原执行者已退出后，按原执行标识解除占用。中断前预留的额度仍计入预算。</summary>
    public Task<RunSnapshot> RecoverAsync(string requestId, long expectedVersion, Guid executionId,
        CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.Interrupted, executionId, token);

    /// <summary>取得未决写入或核对的执行标识，供有接管权的处理人核实旧执行者是否已退出。</summary>
    public async Task<WriteRecoveryTicket> GetWriteRecoveryAsync(string requestId, AgentIdentity inspector,
        CancellationToken token = default)
    {
        var state = await LoadForRecoveryAsync(requestId, inspector, token).ConfigureAwait(false);
        return RecoveryTicket(state);
    }

    /// <summary>在宿主确认原执行者停止后解除一次占用，返回可供核对的票据。此调用不会查单、重发或继续决策。</summary>
    /// <remarks>仅适用于未决写入或查证。票据过期、无法确认退出或并发提交失败时，须重新核实当前状态。</remarks>
    public async Task<ReconciliationTicket> RecoverWriteAsync(string requestId, AgentIdentity inspector,
        WriteRecoveryTicket ticket, CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadForRecoveryAsync(requestId, inspector, token).ConfigureAwait(false);
        if (ticket != RecoveryTicket(state) || !((IWriteRecoveryAccess)definition.Authorization).HasStopped(ticket))
        {
            throw new InvalidOperationException("请核实当前版本和执行标识，并确认原执行者已经退出。");
        }

        var next = state.ApplyControl(RunEventKind.Interrupted, ticket.ExecutionId, clock.GetUtcNow())!;
        var saved = await journal.TrySaveAsync(next, RunEventKind.Interrupted, token,
            state.Owner! with
            {
                Inspector = inspector
            }).ConfigureAwait(false)
            ?? throw new InvalidOperationException("运行已变化，请重新核实占用情况。");
        return Ticket(saved, ticket.OperationId);
    }

    private static WriteRecoveryTicket RecoveryTicket(RunState state) =>
        new(state.Id, state.Pending!.Request.OperationId, state.Version, state.Owner!.Id);

    private async ValueTask<RunState> LoadForRecoveryAsync(string requestId, AgentIdentity inspector, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (definition.Authorization is not IWriteRecoveryAccess access || !SameTenant(inspector))
        {
            throw new UnauthorizedAccessException("当前身份无权解除写入占用。");
        }

        var state = await journal.LoadAsync(new RunKey(definition.Domain, actor, requestId), token).ConfigureAwait(false);
        // 只有写入和查证可能留下待核对的外部效果。不能借此解除决策、普通查询或目标复核的占用。
        if (state.Status != RunStatus.Executing || !state.NeedsEvidence || !profile.Matches(state.Profile) ||
            !CanLookup(state, inspector) || !access.CanRecover(inspector, state.Pending!.Request))
        {
            throw new UnauthorizedAccessException("没有可供当前身份接管的未决写入。");
        }

        return state;
    }

    // 普通控制始终要求发起人有运行权限。过期命令只返回当前状态，不能控制后来领取的动作。
    private async Task<RunSnapshot> ControlAsync(string requestId, long expectedVersion, RunEventKind kind,
        Guid? executionId, CancellationToken token)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (state.Version != expectedVersion || !profile.Matches(state.Profile))
        {
            return Snapshot(state);
        }

        var next = state.ApplyControl(kind, executionId, clock.GetUtcNow());
        if (next is null)
        {
            return Snapshot(state);
        }

        var saved = await journal.TrySaveAsync(next, kind, token, state.Owner is { } owner ? owner with
        {
            Inspector = null
        } : null).ConfigureAwait(false);
        return Snapshot(saved ?? await LoadAsync(requestId, token).ConfigureAwait(false));
    }
}
