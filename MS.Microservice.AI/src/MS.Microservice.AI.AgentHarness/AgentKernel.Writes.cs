using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    private async Task<RunState?> PrepareAsync(RunState state, WriteTool proposal, AgentInput? original,
        CancellationToken token)
    {
        if (CheckWrite(state, proposal) is { } reason)
        {
            return await StopAsync(state, reason, token).ConfigureAwait(false);
        }

        var tool = (MutationTool)definition.Tools[proposal.ToolName];
        WritePlan? plan;
        try
        {
            plan = tool.Handler.Prepare(runtime.Context(state.Loop, original), proposal.Argument);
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

    private AgentStopReason? CheckWrite(RunState state, WriteTool proposal)
    {
        if (state.Loop.Steps.Count >= definition.Limits.MaxSteps)
        {
            return AgentStopReason.StepLimitReached;
        }

        if (clock.GetUtcNow() >= state.Loop.Deadline)
        {
            return AgentStopReason.DeadlineReached;
        }

        if (state.Loop.Usage.ToolCalls >= definition.Limits.MaxToolCalls)
        {
            return AgentStopReason.ToolLimitReached;
        }

        return definition.CheckWrite(actor, proposal);
    }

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
            if (CheckApproval(state, action, false) is { } denied)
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
        // 记录发送意图的同一次提交会消费批准。即便进程此后退出，也只能先核对这笔写入。
        var sending = action with
        {
            Status = WriteStatus.Sending,
            Attempts = action.Attempts + 1,
            LookupUntil = action.Attempts == 0 ? now + policy.LookupWindow : action.LookupUntil,
            Approval = action.Approval is { } grant ? grant with
            {
                ConsumedAt = now
            } : null
        };
        var usage = state.Loop.Usage;
        var reserved = state.Replace(sending) with
        {
            Owner = new Execution(Guid.NewGuid(), clock.GetUtcNow(), request.Tool),
            Loop = state.Loop with
            {
                Usage = usage with
                {
                    ToolCalls = usage.ToolCalls + 1
                }
            }
        };
        return await IssueAsync(reserved, null, token).ConfigureAwait(false);
    }

    private async Task<RunState?> IssueAsync(RunState reserved, AgentIdentity? inspector, CancellationToken token)
    {
        var lookup = inspector is not null;
        var intent = lookup ? RunEventKind.LookupReserved : RunEventKind.WriteReserved;
        if (await journal.TrySaveAsync(reserved, intent, token).ConfigureAwait(false) is null)
        {
            return null;
        }

        var current = await journal.LoadAsync(reserved.Key, token).ConfigureAwait(false);
        if (current.Owner != reserved.Owner)
        {
            return null;
        }

        var action = current.Pending!;
        var request = action.Request;
        var tool = (MutationTool)definition.Tools[request.Tool];
        var recorded = lookup ? RunEventKind.LookupRecorded : RunEventKind.WriteRecorded;
        var now = clock.GetUtcNow();
        if (!lookup && tool is ApprovalTool && CheckApproval(current, action, true) is { } failure)
        {
            return await CompleteAsync(current, s => s.Replace(action with
            {
                Status = WriteStatus.Rejected
            })
                .Finish(s.Loop.Stop(failure)), recorded, token).ConfigureAwait(false);
        }

        var allowed = inspector is not null
            ? CanLookup(current, inspector) && now < action.LookupUntil
            : CanSeeEvidence(current) && definition.CheckWrite(actor, new WriteTool(request.Tool, request.Argument)) is null
                && !current.CancelRequested && !current.Paused && now < current.Loop.Deadline && now < action.RetryUntil;
        if (!allowed)
        {
            // 领取后条件发生变化，尚未外调，可以确定本次没有写入。
            return await CompleteAsync(current, s => SkipCall(s, lookup), recorded, token).ConfigureAwait(false);
        }

        var deadline = lookup ? action.LookupUntil : current.Loop.Deadline;
        var timeout = deadline - now < tool.Policy.Timeout ? deadline - now : tool.Policy.Timeout;
        var receipt = await CallAsync(tool, request, lookup, timeout, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await CompleteAsync(current, s => RecordReceipt(s, receipt, lookup), recorded, token).ConfigureAwait(false);
    }

    private RunState SkipCall(RunState state, bool lookup)
    {
        var action = state.Pending!;
        if (lookup)
        {
            return state.Replace(action with
            {
                Status = WriteStatus.Uncertain
            }).Finish(state.Loop);
        }

        // 只有仍持有执行权且尚未调用处理器的进程能确认未发送。恢复进程只能按原键查证。
        var usage = state.Loop.Usage;
        var loop = state.Loop with
        {
            Usage = usage with
            {
                ToolCalls = usage.ToolCalls - 1
            }
        };
        var unsent = action with
        {
            Status = WriteStatus.Ready,
            Attempts = action.Attempts - 1
        };
        if (state.Paused && !state.CancelRequested && action.Approval is { } grant)
        {
            // 原批准已在领取时消费。恢复后必须重新批准同一份请求，不能延长原来的有效期。
            unsent = unsent with
            {
                Status = WriteStatus.WaitingApproval,
                Approval = new ApprovalRecord(Guid.NewGuid(), grant.RequestDigest, grant.ExpiresAt)
            };
        }

        if (state.CancelRequested || state.Paused)
        {
            return state.Replace(unsent).Finish(loop);
        }

        var reason = clock.GetUtcNow() >= state.Loop.Deadline ? AgentStopReason.DeadlineReached :
            clock.GetUtcNow() >= action.RetryUntil ? AgentStopReason.IdempotencyExpired : AgentStopReason.AccessDenied;
        return state.Replace(unsent).Finish(loop.Stop(reason));
    }

    private async ValueTask<WriteReceipt?> CallAsync(MutationTool tool, WriteRequest request, bool lookup,
        TimeSpan timeout, CancellationToken token)
    {
        using var timer = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timer.Token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            return lookup
                ? await tool.Handler.LookupAsync(request, linked.Token).ConfigureAwait(false)
                : await tool.Handler.ExecuteAsync(request, linked.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // 下游可能先提交再断开连接。异常不能证明写入失败，也不能把异常正文交给模型。
            return null;
        }
    }
}
