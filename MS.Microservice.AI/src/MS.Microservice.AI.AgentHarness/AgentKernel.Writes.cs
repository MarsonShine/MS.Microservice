using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    // 此时只保存准备写入的内容、目标版本和操作键。即使审批跨越多次重启，最终提交的也必须是同一份请求。
    internal async Task<RunState?> PrepareAsync(RunState state, WriteTool proposal, AgentInput? original,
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

        // 模型可能给同一笔订单换一个调用编号。用业务方提供的 Intent 判断是否已经申请过。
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

    // 等待审批时，权限、剩余额度或截止时间都可能发生变化。提交前要重新检查。
    private AgentStopReason? CheckWrite(RunState state, WriteTool proposal) =>
        runtime.Budget.CheckStep(state.Loop, clock.GetUtcNow()) ?? runtime.Budget.CheckTool(state.Loop)
            ?? definition.CheckWrite(actor, proposal);

    // 审批通过后，目标可能已经变了。例如，供应商可能在审批期间调价，下单前还要再查一次报价。
    internal async Task<RunState?> DispatchAsync(RunState state, WriteAction action, CancellationToken token)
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

    // 写入和查询结果使用不同的权限和期限。即使采购人已不能下单，获授权的财务人员仍可能需要查单。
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

        // 等待回执时用户可能已暂停或取消任务。遇到版本冲突，只需按新状态保存这份回执，无须再次核验。
        var verified = receipt is not null && ValidReceipt(action, receipt) ? receipt : null;
        return await CompleteAsync(current, s => s.ApplyReceipt(verified, lookup, clock.GetUtcNow()), recorded, token,
            lookupDispatched: lookup ? true : null).ConfigureAwait(false);
    }

    // 只有确定还没调用处理器，才能退回这一次的额度。保存时若任务状态已变，还要重新判断是否需要审批。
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
                // 登记发送时，原批准就已用过。暂停后要对同一份请求重新审批，到期时间仍按原申请计算。
                var replacement = !state.CancelRequested && action.Approval is { } grant
                    ? new ApprovalRecord(Guid.NewGuid(), grant.RequestDigest, grant.ExpiresAt) : null;
                return state.SkipWrite(reason: null, replacement);
            }

            var reason = clock.GetUtcNow() >= state.Loop.Deadline ? AgentStopReason.DeadlineReached :
                clock.GetUtcNow() >= action.RetryUntil ? AgentStopReason.IdempotencyExpired : denied ?? AgentStopReason.AccessDenied;
            return state.SkipWrite(reason, replacement: null);
        }
    }

    // 调用处理器之前就超时，才能断定请求没发出去。调用之后收不到回执，必须保留原操作键以便查证。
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
            // 下游可能刚提交就断开了连接。保留待核对状态，也不要把异常原文交给模型。
            return (true, null);
        }
    }
}
