using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentWorkflowHost
{
    /// <summary>请求暂停任务并返回当前进度。正在执行的调用会继续，返回时任务可能仍在执行。</summary>
    public Task<RunSnapshot> PauseAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.PauseRequested, null, token);

    /// <summary>解除暂停，保留原来的截止时间。</summary>
    /// <remarks>解除暂停后，需调用 <see cref="StepAsync"/> 或 <see cref="RunAsync"/> 才会继续执行。若暂停期间已过截止时间，任务会直接结束。</remarks>
    public Task<RunSnapshot> ResumeAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.Resumed, null, token);

    /// <summary>取消任务，阻止后续操作。</summary>
    /// <remarks>若只是关闭宿主，请取消当前调用的令牌，以便下次继续。取消任务也不能撤回已经发出的订单。</remarks>
    public Task<RunSnapshot> CancelAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.CancelRequested, null, token);

    /// <summary>按快照中的执行标识将当前步骤标为中断，返回最新进度。</summary>
    /// <remarks>请先确认原执行者确已停止。已经预留的额度不会退回。如果写入结果未知，下一步应按原操作键查询结果。</remarks>
    public Task<RunSnapshot> RecoverAsync(string requestId, long expectedVersion, Guid executionId,
        CancellationToken token = default) =>
        ControlAsync(requestId, expectedVersion, RunEventKind.Interrupted, executionId, token);

    /// <summary>获取当前写入或查单操作的执行标识，供宿主核实原执行者是否已经退出。</summary>
    /// <remarks>核对人必须同时有权查询这笔业务并接手处理。取得票据不会中断原执行者。</remarks>
    public async Task<WriteRecoveryTicket> GetWriteRecoveryAsync(string requestId, AgentIdentity inspector,
        CancellationToken token = default)
    {
        var state = await LoadForRecoveryAsync(requestId, inspector, token).ConfigureAwait(false);
        return RecoveryTicket(state);
    }

    /// <summary>在宿主确认原执行者已停止后，允许核对人接手，并返回查询原操作所需的票据。</summary>
    /// <remarks>将返回的票据传给 <see cref="ReconcileAsAsync"/> 才会查询结果。接手时不会重发请求或继续执行任务。
    /// 若无法确认原执行者已退出，或票据与当前版本不符，请重新核实执行状态。</remarks>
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
        // 接管是为了查清已经发出的写入有没有生效。不能用这个权限中断模型调用、普通查询或审批后的目标检查。
        if (state.Status != RunStatus.Executing || !state.NeedsEvidence || !profile.Matches(state.Profile) ||
            !CanLookup(state, inspector) || !access.CanRecover(inspector, state.Pending!.Request))
        {
            throw new UnauthorizedAccessException("没有可供当前身份接管的未决写入。");
        }

        return state;
    }

    // 用户发出命令时看到的可能是旧进度。版本一旦变化，只返回最新状态，避免误停下一步。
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
