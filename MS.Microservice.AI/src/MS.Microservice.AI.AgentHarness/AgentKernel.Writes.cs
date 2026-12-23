using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    // 先把请求内容、目标版本和操作键一起冻结。准备阶段只写运行快照，恢复时沿用原请求。
    private async Task<RunState?> PrepareAsync(RunState state, WriteTool proposal, AgentInput? original,
        CancellationToken token)
    {
        if (CheckWrite(state, proposal) is { } reason)
        {
            return await StopAsync(state, reason, token).ConfigureAwait(false);
        }

        if (runtime.Context(state.Loop, original) is not { } context)
        {
            return await StopAsync(state, AgentStopReason.AuthorizationFailed, token).ConfigureAwait(false);
        }

        var tool = (MutationTool)definition.Tools[proposal.ToolName];
        WritePlan? plan;
        try
        {
            plan = tool.Handler.Prepare(context, proposal.Argument);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            return await StopAsync(state, AgentStopReason.ToolFailed, token).ConfigureAwait(false);
        }

        if (plan is null || string.IsNullOrWhiteSpace(plan.Intent) || string.IsNullOrWhiteSpace(plan.Target) ||
            string.IsNullOrWhiteSpace(plan.TargetVersion) || string.IsNullOrWhiteSpace(plan.Payload) ||
            string.IsNullOrWhiteSpace(plan.Preview))
        {
            return await StopAsync(state, AgentStopReason.InvalidProposal, token).ConfigureAwait(false);
        }

        // 模型换了调用编号也可能是在申请同一笔业务。领域给出意图，内核只为新意图分配操作键。
        var previous = state.Actions.FirstOrDefault(a =>
            a.Request.Tool == proposal.ToolName && a.Request.Plan.Intent == plan.Intent);
        if (previous is not null)
        {
            var duplicate = previous.Request.Plan == plan && previous.Request.Argument == proposal.Argument;
            return await StopAsync(state, duplicate ? AgentStopReason.NoProgress : AgentStopReason.IntentConflict, token)
                .ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        var request = new WriteRequest(Guid.NewGuid(), state.Id, state.Key, tool.Contract.Name, tool.Contract.Version,
            proposal.Argument, plan, now);
        var action = new WriteAction(request, WriteStatus.Ready, now + tool.Policy.IdempotencyWindow,
            now + tool.Policy.LookupWindow);
        var kind = RunEventKind.Prepared;
        if (tool is ApprovalTool approval)
        {
            var lifetime = state.Loop.Deadline - now;
            var expires = lifetime < approval.ValidFor ? state.Loop.Deadline : now + approval.ValidFor;
            action = action with
            {
                Status = WriteStatus.WaitingApproval,
                RetryUntil = expires,
                Approval = new ApprovalRecord(Guid.NewGuid(), request.Digest(), expires)
            };
            kind = RunEventKind.ApprovalRequested;
        }

        var prepared = state with
        {
            Actions = state.Actions.Add(action)
        };
        return await journal.TrySaveAsync(prepared, kind, token).ConfigureAwait(false);
    }

    // 准备到派发之间可能经历长时间的审批，两处都要检查期限、额度和当前写权限。
    private AgentStopReason? CheckWrite(RunState state, WriteTool proposal) =>
        runtime.Budget.CheckStep(state.Loop, clock.GetUtcNow()) ?? runtime.Budget.CheckTool(state.Loop)
            ?? definition.CheckWrite(actor, proposal);

    // 刚获批的请求先复核目标。只有已就绪且仍在幂等期内的请求才可以领取发送权。
    private async Task<RunState?> DispatchAsync(RunState state, WriteAction action, CancellationToken token)
    {
        var request = action.Request;
        var proposal = new WriteTool(request.Tool, request.Argument);
        if (CheckWrite(state, proposal) is { } reason)
        {
            return await StopAsync(state, reason, token).ConfigureAwait(false);
        }

        if (definition.Tools[request.Tool] is ApprovalTool guarded)
        {
            if (CheckApproval(state, action, consumed: false) is { } denied)
            {
                return await StopAsync(state, denied, token).ConfigureAwait(false);
            }

            if (action.Status == WriteStatus.Approved)
            {
                return await ValidateTargetAsync(state, action, guarded, token).ConfigureAwait(false);
            }
        }

        if (action.Status != WriteStatus.Ready)
        {
            return await StopAsync(state, AgentStopReason.ApprovalMismatch, token).ConfigureAwait(false);
        }

        if (clock.GetUtcNow() >= action.RetryUntil)
        {
            return await StopAsync(state, AgentStopReason.IdempotencyExpired, token).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        var policy = ((MutationTool)definition.Tools[request.Tool]).Policy;
        var owner = new Execution(Guid.NewGuid(), clock.GetUtcNow(), request.Tool);
        var reserved = state.ReserveWrite(action, policy.LookupWindow, now, owner);
        return await IssueAsync(reserved, inspector: null, token).ConfigureAwait(false);
    }

    // 领取后重新检查派发条件。查证沿用原操作键和独立期限，由 CanLookup 区分核对人授权和旧策略下的原写权限。
    private async Task<RunState?> IssueAsync(RunState reserved, AgentIdentity? inspector, CancellationToken token)
    {
        var lookup = inspector is not null;
        var intent = lookup ? RunEventKind.LookupReserved : RunEventKind.WriteReserved;
        var current = await journal.TryClaimAsync(reserved, intent, token).ConfigureAwait(false);
        if (current is null)
        {
            return null;
        }

        var action = current.Pending!;
        var request = action.Request;
        var tool = (MutationTool)definition.Tools[request.Tool];
        var recorded = lookup ? RunEventKind.LookupRecorded : RunEventKind.WriteRecorded;
        var now = clock.GetUtcNow();
        if (!lookup && tool is ApprovalTool && CheckApproval(current, action, consumed: true) is { } failure)
        {
            return await CompleteAsync(current, s => s.Replace(action with
            {
                Status = WriteStatus.Rejected
            })
                .Finish(AgentBudget.ReleaseTool(s.Loop).Stop(failure)), recorded, token).ConfigureAwait(false);
        }

        var denied = inspector is not null
            ? AgentDefinition.CheckAccess(() => CanLookup(current, inspector))
            : CheckEvidence(current) ?? definition.CheckWrite(actor, new WriteTool(request.Tool, request.Argument));
        var blocked = lookup ? now >= action.LookupUntil :
            current.CancelRequested || current.Paused || now >= current.Loop.Deadline || now >= action.RetryUntil;
        if (denied.HasValue || blocked)
        {
            return await SkipCallAsync(current, lookup, denied, token).ConfigureAwait(false);
        }

        var deadline = lookup ? action.LookupUntil : current.Loop.Deadline;
        var timeout = deadline - now < tool.Policy.Timeout ? deadline - now : tool.Policy.Timeout;
        var (dispatched, receipt) = await CallAsync(tool, request, lookup, timeout, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!dispatched)
        {
            return await SkipCallAsync(current, lookup, AgentStopReason.ToolFailed, token).ConfigureAwait(false);
        }

        // 匹配回执只做一次。提交遇到暂停或取消时，用同一份已验证的事实重新计算状态。
        var verified = receipt is not null && ValidReceipt(action, receipt) ? receipt : null;
        return await CompleteAsync(current, s => s.ApplyReceipt(verified, lookup, clock.GetUtcNow()), recorded, token,
            lookupDispatched: lookup ? true : null).ConfigureAwait(false);
    }

    // 只在确定未调用处理器时退回预留。提交冲突后按最新控制请求重新判断是否需要重批。
    private Task<RunState?> SkipCallAsync(RunState claim, bool lookup, AgentStopReason? denied, CancellationToken token)
    {
        if (lookup)
        {
            return CompleteAsync(claim, state => state.SkipLookup(), RunEventKind.LookupRecorded, token,
                lookupDispatched: false);
        }

        return CompleteAsync(claim, FinishUnsentWrite, RunEventKind.WriteRecorded, token);

        RunState FinishUnsentWrite(RunState state)
        {
            var action = state.Pending!;
            if (state.CancelRequested || state.Paused)
            {
                // 原批准已在领取时消费。暂停后只能重批同一个请求，且不能延长有效期。
                var replacement = !state.CancelRequested && action.Approval is { } grant
                    ? new ApprovalRecord(Guid.NewGuid(), grant.RequestDigest, grant.ExpiresAt) : null;
                return state.SkipWrite(reason: null, replacement);
            }

            var reason = clock.GetUtcNow() >= state.Loop.Deadline ? AgentStopReason.DeadlineReached :
                clock.GetUtcNow() >= action.RetryUntil ? AgentStopReason.IdempotencyExpired : denied ?? AgentStopReason.AccessDenied;
            return state.SkipWrite(reason, replacement: null);
        }
    }

    // 仅在调用处理器前超时才返回未派发。进入处理器后即使没有回执，也必须保留原键供后续查证。
    private async ValueTask<(bool Dispatched, WriteReceipt? Receipt)> CallAsync(MutationTool tool, WriteRequest request, bool lookup,
        TimeSpan timeout, CancellationToken token)
    {
        using var timer = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timer.Token);
        token.ThrowIfCancellationRequested();
        if (timer.IsCancellationRequested)
        {
            return (false, null);
        }

        try
        {
            var receipt = lookup
                ? await tool.Handler.LookupAsync(request, linked.Token).ConfigureAwait(false)
                : await tool.Handler.ExecuteAsync(request, linked.Token).ConfigureAwait(false);
            return (true, receipt);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // 下游可能先提交再断开连接。异常不能证明写入失败，也不能把异常正文交给模型。
            return (true, null);
        }
    }
}
