using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentWorkflowHost
{
    /// <summary>向同一租户内有审批权的人员返回待审申请。</summary>
    /// <remarks>请使用宿主认证的审批人身份。预览包含完整请求和业务参数，只能交给审批人。
    /// 没有可供当前人员审批的申请时抛出 <see cref="UnauthorizedAccessException"/>。</remarks>
    public async Task<ApprovalPreview> GetApprovalAsync(string requestId, AgentIdentity reviewer,
        CancellationToken token = default)
    {
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (state.Status != RunStatus.WaitingApproval || state.Pending is not { Approval: { } approval } action ||
            !profile.Matches(state.Profile) || !CanApprove(reviewer, action.Request))
        {
            throw new UnauthorizedAccessException("没有可供当前审批人查看的申请。");
        }

        return new ApprovalPreview(state.Version, approval.ApprovalId, action.Request,
            approval.RequestDigest, approval.ExpiresAt);
    }

    /// <summary>记录审批人对指定申请的决定，返回当前审批结果。</summary>
    /// <remarks>请原样传回审批人看到的预览。若版本已变或申请已有决定，返回已保存的状态。重复提交不会再次批准同一笔写入，也不会调用工具。</remarks>
    public async Task<ApprovalResult> DecideAsync(string requestId, AgentIdentity reviewer,
        ApprovalPreview preview, ApprovalChoice choice, CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        if (choice is not (ApprovalChoice.Approve or ApprovalChoice.Decline))
        {
            throw new ArgumentOutOfRangeException(nameof(choice));
        }

        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        var action = state.Actions.FirstOrDefault(a => a.Approval?.ApprovalId == preview.ApprovalId);
        if (action?.Approval is not { } approval || !profile.Matches(state.Profile) || !CanApprove(reviewer, action.Request))
        {
            throw new UnauthorizedAccessException("当前身份无权决定这份申请。");
        }

        if (preview.Request != action.Request || preview.RequestDigest != approval.RequestDigest ||
            preview.ExpiresAt != approval.ExpiresAt || preview.RequestDigest != action.Request.Digest())
        {
            throw new ArgumentException("审批内容与原申请不一致。请重新读取预览。", nameof(preview));
        }

        if (state.Version != preview.Version || state.Status != RunStatus.WaitingApproval ||
            state.Pending != action || approval.Choice.HasValue)
        {
            return DecisionResult(state, preview.ApprovalId);
        }

        await runtime.LoadInputAsync(requestId, state.Input, token).ConfigureAwait(false);
        var expired = clock.GetUtcNow() >= approval.ExpiresAt;
        if (!expired)
        {
            choice = await ApprovalWorkflow.DecideAsync(state.Wait!, approval, choice, token).ConfigureAwait(false);
        }

        if (!CanApprove(reviewer, action.Request))
        {
            throw new UnauthorizedAccessException("当前身份无权决定这份申请。");
        }

        var now = clock.GetUtcNow();
        RunState? saved;
        if (expired || now >= approval.ExpiresAt)
        {
            saved = await ExpireAsync(state, token).ConfigureAwait(false);
        }
        else
        {
            var next = state.RecordApproval(action, reviewer, choice, now);
            saved = await journal.TrySaveAsync(next, RunEventKind.ApprovalDecided, token).ConfigureAwait(false);
        }

        return DecisionResult(saved ?? await LoadAsync(requestId, token).ConfigureAwait(false), preview.ApprovalId);
    }

    private static ApprovalResult DecisionResult(RunState state, Guid id) => new(state.Version,
        state.Status, state.Actions.FirstOrDefault(a => a.Approval?.ApprovalId == id)?.Approval?.Choice, state.Loop.StopReason);

    private ValueTask<RunState?> ExpireAsync(RunState state, CancellationToken token)
    {
        var next = state.Replace(state.Pending! with
        {
            Status = WriteStatus.Rejected
        });
        return journal.TrySaveAsync(next.Finish(state.Loop.Stop(AgentStopReason.ApprovalExpired)),
            RunEventKind.ApprovalExpired, token);
    }

    private bool CanApprove(AgentIdentity reviewer, WriteRequest request) =>
        reviewer.TenantId == actor.TenantId && !string.IsNullOrWhiteSpace(reviewer.SubjectId) &&
        !string.IsNullOrWhiteSpace(reviewer.AgentId) &&
        definition.Tools[request.Tool] is ApprovalTool tool && tool.Gate.CanApprove(reviewer, request);

    // 保存发送记录时就把这份批准标为已用，避免进程重启后重复下单。
    // 保存前要确认批准还没用过，发送前要确认标记已保存。两次都要检查审批人是否仍有权限。
    private AgentStopReason? CheckApproval(RunState state, WriteAction action, bool consumed)
    {
        var request = action.Request;
        if (action.Approval is not { Choice: ApprovalChoice.Approve, Reviewer: { } reviewer } approval ||
            request.RunId != state.Id || request.Scope != state.Key ||
            request.ToolVersion != definition.Tools[request.Tool].Contract.Version ||
            approval.RequestDigest != request.Digest() || approval.ConsumedAt.HasValue != consumed)
        {
            return AgentStopReason.ApprovalMismatch;
        }

        if (clock.GetUtcNow() >= approval.ExpiresAt)
        {
            return AgentStopReason.ApprovalExpired;
        }

        return AgentDefinition.CheckAccess(() => CanApprove(reviewer, request));
    }

    // 检查目标本身就要调用一次工具。先保存检查结果，下一步才能发送写入请求。
    private async Task<RunState?> ValidateTargetAsync(RunState state, WriteAction action,
        ApprovalTool tool, CancellationToken token)
    {
        var start = clock.GetUtcNow();
        var reserved = state with
        {
            Owner = new Execution(Guid.NewGuid(), start, action.Request.Tool),
            Loop = AgentBudget.ReserveTool(state.Loop)
        };
        var current = await journal.TryClaimAsync(reserved, RunEventKind.TargetReserved, token).ConfigureAwait(false);
        if (current is null)
        {
            return null;
        }

        if (current.CancelRequested || current.Paused)
        {
            return await CompleteAsync(current, s => s.Finish(state.Loop), RunEventKind.TargetRecorded, token)
                .ConfigureAwait(false);
        }

        var request = action.Request;
        var failure = CheckEvidence(current) ?? definition.CheckWrite(actor, new WriteTool(request.Tool, request.Argument))
            ?? CheckApproval(current, action, consumed: false);
        if (failure is { } reason)
        {
            return await CompleteAsync(current, s => s.Finish(state.Loop.Stop(reason)), RunEventKind.TargetRecorded, token)
                .ConfigureAwait(false);
        }

        var remaining = action.Approval!.ExpiresAt - clock.GetUtcNow();
        var verdict = await ReadTargetAsync(tool, action.Request, remaining, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await CompleteAsync(current,
            s => s.RecordTarget(action, verdict, CheckApproval(s, action, consumed: false)),
            RunEventKind.TargetRecorded, token).ConfigureAwait(false);
    }

    // 复核不能超过工具的超时时间，也不能超过批准的有效期。没有得到明确答复就不能写入。
    private async ValueTask<TargetVerdict> ReadTargetAsync(ApprovalTool tool, WriteRequest request,
        TimeSpan remaining, CancellationToken token)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return TargetVerdict.Blocked;
        }

        var timeout = remaining < tool.Policy.Timeout ? remaining : tool.Policy.Timeout;
        using var timer = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            var result = await tool.Gate.CheckTargetAsync(request, linked.Token).ConfigureAwait(false);
            return timer.IsCancellationRequested ? TargetVerdict.Blocked : result;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return TargetVerdict.Blocked;
        }
    }
}
