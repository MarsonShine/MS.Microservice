using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    /// <summary>只返回当前待批的请求。运行发起人和审批人均由宿主从可信身份取得。</summary>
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

    /// <summary>保存一次决定，不执行工具。重复通知只返回已经保存的决定，不会恢复原审批的执行权。</summary>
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
            var accepted = choice == ApprovalChoice.Approve;
            var decided = action with
            {
                Status = accepted ? WriteStatus.Approved : WriteStatus.Rejected,
                Approval = approval with
                {
                    Reviewer = reviewer,
                    Choice = choice,
                    DecidedAt = now
                }
            };
            var next = state.Replace(decided);
            if (!accepted)
            {
                next = next.Finish(next.Loop.Stop(AgentStopReason.ApprovalDeclined));
            }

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

        return CanApprove(reviewer, request) ? null : AgentStopReason.AccessDenied;
    }

    private async Task<RunState?> ValidateTargetAsync(RunState state, WriteAction action,
        ApprovalTool tool, CancellationToken token)
    {
        var start = clock.GetUtcNow();
        var usage = state.Loop.Usage;
        var reserved = state with
        {
            Owner = new Execution(Guid.NewGuid(), start, action.Request.Tool),
            Loop = state.Loop with
            {
                Usage = usage with
                {
                    ToolCalls = usage.ToolCalls + 1
                }
            }
        };
        if (await journal.TrySaveAsync(reserved, RunEventKind.TargetReserved, token).ConfigureAwait(false) is null)
        {
            return null;
        }

        var current = await journal.LoadAsync(state.Key, token).ConfigureAwait(false);
        if (current.Owner != reserved.Owner)
        {
            return null;
        }

        if (current.CancelRequested || current.Paused)
        {
            return await CompleteAsync(current, s => s.Finish(state.Loop), RunEventKind.TargetRecorded, token)
                .ConfigureAwait(false);
        }

        var request = action.Request;
        var failure = CanSeeEvidence(current)
            ? definition.CheckWrite(actor, new WriteTool(request.Tool, request.Argument)) ?? CheckApproval(current, action, false)
            : AgentStopReason.AccessDenied;
        if (failure is { } reason)
        {
            return await CompleteAsync(current, s => s.Finish(s.Loop.Stop(reason)), RunEventKind.TargetRecorded, token)
                .ConfigureAwait(false);
        }

        var remaining = action.Approval!.ExpiresAt - clock.GetUtcNow();
        var verdict = await ReadTargetAsync(tool, action.Request, remaining, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await CompleteAsync(current, s => RecordTarget(s, action, verdict), RunEventKind.TargetRecorded, token)
            .ConfigureAwait(false);
    }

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

    private RunState RecordTarget(RunState state, WriteAction action, TargetVerdict verdict)
    {
        if (CheckApproval(state, action, false) is { } failure)
        {
            return state.Finish(state.Loop.Stop(failure));
        }

        switch (verdict)
        {
            case TargetVerdict.Current:
                return state.Replace(action with
                {
                    Status = WriteStatus.Ready
                }).Finish(state.Loop);
            case TargetVerdict.Changed:
                return Supersede(state, action);
            default:
                return state.Replace(action with
                {
                    Status = WriteStatus.Rejected
                })
                    .Finish(state.Loop.Stop(AgentStopReason.TargetBlocked));
        }
    }

    private static RunState Supersede(RunState state, WriteAction action)
    {
        var changed = new TargetChangedStep(state.Loop.Steps.Count + 1, action.Request.OperationId);
        var loop = state.Loop.Append(changed, feedback: "目标版本已变化，请重新查询并按最新资料申请审批。");
        return state.Replace(action with
        {
            Status = WriteStatus.Superseded
        }).Finish(loop);
    }
}
