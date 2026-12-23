using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    /// <summary>为同租户内有权审批的人员读取待批请求。审批人身份须来自宿主认证。</summary>
    /// <remarks>预览包含完整写入请求、业务参数和原始载荷，仅供审批使用。没有可见申请时抛出 <see cref="UnauthorizedAccessException"/>。</remarks>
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

    /// <summary>按原预览保存一次决定，不执行工具。版本落后时返回当前决定，重复通知不能让已消费的批准再次生效。</summary>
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
        if (!CanApprove(reviewer, action.Request))
        {
            throw new UnauthorizedAccessException("当前身份无权决定这份申请。");
        }

        var now = clock.GetUtcNow();
        RunState? saved;
        if (now >= approval.ExpiresAt)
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

    // 复核和领取前只接受未消费的批准。派发前则须确认本次领取已消费同一批准，且审批人仍有权限。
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

    // 目标复核单独占一次工具调用。复核通过后先提交结果，下一步才允许领取写入。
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

    // 复核时间受工具超时和批准剩余期限共同限制。超时或异常都不能当作目标未变。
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
