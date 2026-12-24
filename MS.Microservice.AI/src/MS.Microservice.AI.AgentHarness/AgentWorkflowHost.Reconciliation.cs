using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentWorkflowHost
{
    /// <summary>按原操作键查询写入结果，返回更新后的进度。</summary>
    /// <remarks>每次最多查询一次，不会重新写入。查询有自己的次数和期限限制。</remarks>
    public async Task<RunSnapshot> ReconcileAsync(string requestId, long expectedVersion, Guid operationId,
        CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (!CanReconcile(state, expectedVersion, operationId))
        {
            return Snapshot(state);
        }

        return Snapshot(await LookupAsync(state, actor, token).ConfigureAwait(false));
    }

    /// <summary>为核对人获取尚未确认的操作编号和任务进度。</summary>
    /// <remarks>用原发起人的身份定位任务，用核对人的权限决定能否查询。票据不含原始业务数据。</remarks>
    public async Task<ReconciliationTicket> GetReconciliationAsync(string requestId, AgentIdentity inspector,
        CancellationToken token = default)
    {
        var state = await LoadForInspectionAsync(requestId, inspector, token).ConfigureAwait(false);
        return Ticket(state, state.Pending!.Request.OperationId);
    }

    /// <summary>使用核对人的票据查询一次原操作的结果，返回最新进度。</summary>
    /// <remarks>票据失效后请重新获取。即使确认已经写入，也不会替发起人继续执行任务、申请审批或再次写入。</remarks>
    public async Task<ReconciliationTicket> ReconcileAsAsync(string requestId, AgentIdentity inspector,
        ReconciliationTicket ticket, CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadForInspectionAsync(requestId, inspector, token).ConfigureAwait(false);
        RequireCurrentTicket(state, ticket);
        var result = await LookupAsync(state, inspector, token).ConfigureAwait(false);
        return Ticket(result, ticket.OperationId);
    }

    /// <summary>由核对人提交经人工核实的写入结果，返回更新后的票据。</summary>
    /// <remarks>核对人还须有权确认结果。请提供与原操作匹配的回执和凭据编号，只接受已生效或确定未生效的结论。</remarks>
    public async Task<ReconciliationTicket> ResolveAsAsync(string requestId, AgentIdentity reviewer,
        ReconciliationTicket ticket, WriteReceipt receipt, string evidenceReference, CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadForInspectionAsync(requestId, reviewer, token).ConfigureAwait(false);
        RequireCurrentTicket(state, ticket);
        var result = await ReviewAsync(state, reviewer, receipt, evidenceReference, delegated: true, token).ConfigureAwait(false);
        return Ticket(result, ticket.OperationId);
    }

    private static ReconciliationTicket Ticket(RunState state, Guid operationId) =>
        new(state.Id, operationId, state.Version, state.Status);

    private static void RequireCurrentTicket(RunState state, ReconciliationTicket ticket)
    {
        if (ticket != Ticket(state, state.Pending!.Request.OperationId))
        {
            throw new InvalidOperationException("运行或操作已变化，请重新取得核对信息。");
        }
    }

    // 发起人离职后，财务仍可能需要查清最后一笔订单。因此这里只用发起人的身份查找任务。
    private async ValueTask<RunState> LoadForInspectionAsync(string requestId, AgentIdentity inspector, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (definition.Authorization is not IReconciliationAccess || !SameTenant(inspector))
        {
            throw new UnauthorizedAccessException("当前身份无权核对这次写入。");
        }

        var key = new RunKey(definition.Domain, actor, requestId);
        var state = await journal.LoadAsync(key, token).ConfigureAwait(false);
        if (state.Status is not (RunStatus.NeedsReconciliation or RunStatus.WaitingExternal) ||
            !profile.Matches(state.Profile) || !CanLookup(state, inspector))
        {
            throw new UnauthorizedAccessException("没有可供当前身份核对的操作。");
        }

        return state;
    }

    private bool SameTenant(AgentIdentity person) => person.TenantId == actor.TenantId &&
        !string.IsNullOrWhiteSpace(person.SubjectId) && !string.IsNullOrWhiteSpace(person.AgentId);

    // 先确认请求属于当前任务且工具版本一致，避免把其他任务的数据交给当前工具的权限检查代码。
    private bool CanLookup(RunState state, AgentIdentity inspector)
    {
        if (!SameTenant(inspector) || state.Pending?.Request is not { } request ||
            request.RunId != state.Id || request.Scope != state.Key ||
            !definition.Tools.TryGetValue(request.Tool, out var tool) || tool is not MutationTool ||
            request.ToolVersion != tool.Contract.Version)
        {
            return false;
        }

        // 未配置独立的核对权限时，只有仍能查看相关证据并执行原写入的发起人可以查证。
        return definition.Authorization is IReconciliationAccess access
            ? access.CanReconcile(inspector, request)
            : inspector == actor && CheckEvidence(state) is null &&
                definition.CheckWrite(actor, new WriteTool(request.Tool, request.Argument)) is null;
    }

    private async ValueTask<RunState> LookupAsync(RunState state, AgentIdentity inspector, CancellationToken token)
    {
        var workflow = new AgentWorkflow(runtime, state.Loop, null, this, state, continuous: false);
        await workflow.RunAsync(token, inspector).ConfigureAwait(false);
        return workflow.Saved ?? await journal.LoadAsync(state.Key, token).ConfigureAwait(false);
    }

    // 下游要求稍后再查时，提前调用不扣次数。即使用完查询次数，也不能认定写入失败。
    internal async ValueTask<RunState?> ClaimLookupAsync(RunState state, AgentIdentity inspector, CancellationToken token)
    {
        if (!CanLookup(state, inspector))
        {
            throw new UnauthorizedAccessException("当前身份无权核对这次写入。");
        }

        await runtime.LoadInputAsync(state.Key.RequestId, state.Input, token).ConfigureAwait(false);
        if (!CanLookup(state, inspector))
        {
            throw new UnauthorizedAccessException("当前身份无权核对这次写入。");
        }

        var action = state.Pending!;
        var tool = (MutationTool)definition.Tools[action.Request.Tool];
        var now = clock.GetUtcNow();
        if (now >= action.LookupUntil || action.Lookups >= tool.Policy.MaxLookups)
        {
            if (action.Status == WriteStatus.Pending)
            {
                var expired = state.Replace(action with
                {
                    Status = WriteStatus.Uncertain,
                    CheckAfter = null
                });
                return await journal.TrySaveAsync(expired, RunEventKind.LookupRecorded, token, lookupDispatched: false)
                    .ConfigureAwait(false);
            }

            return state;
        }

        if (action.CheckAfter > now)
        {
            return state;
        }

        var reserved = state.Replace(action with
        {
            Lookups = action.Lookups + 1
        }) with
        {
            Owner = new Execution(Guid.NewGuid(), now, action.Request.Tool, inspector)
        };
        return await journal.TryClaimAsync(reserved, RunEventKind.LookupReserved, token).ConfigureAwait(false);
    }

    /// <summary>为当前任务提交人工核实的结果，返回最新进度。</summary>
    /// <remarks>宿主须核实处理人身份和凭据来源。只能确认原操作已生效或确定未生效，不能据此批准新的写入。</remarks>
    public async Task<RunSnapshot> ResolveAsync(string requestId, long expectedVersion, AgentIdentity reviewer,
        WriteReceipt receipt, string evidenceReference, CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceReference);
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (!CanReconcile(state, expectedVersion, receipt.OperationId))
        {
            return Snapshot(state);
        }

        return Snapshot(await ReviewAsync(state, reviewer, receipt, evidenceReference, delegated: false, token).ConfigureAwait(false));
    }

    private async ValueTask<RunState> ReviewAsync(RunState state, AgentIdentity reviewer,
        WriteReceipt receipt, string evidenceReference, bool delegated, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceReference);
        var action = state.Pending!;
        if (!SameTenant(reviewer) || definition.ResultReview?.CanReview(reviewer, action.Request) != true)
        {
            throw new UnauthorizedAccessException("当前处理人无权确认这笔业务的结果。");
        }

        await runtime.LoadInputAsync(state.Key.RequestId, state.Input, token).ConfigureAwait(false);
        if (receipt.Outcome is not (WriteOutcome.Confirmed or WriteOutcome.NotApplied) || !ValidReceipt(action, receipt))
        {
            throw new ArgumentException("核实结果必须与原请求和业务记录相符。", nameof(receipt));
        }

        // 读取资料期间可能有人调整权限。保存前要确认处理人仍有权提交核实结果。
        // ResolveAsync 还要检查发起人能否访问任务，ResolveAsAsync 则检查核对人能否查询这笔业务。
        var allowed = delegated ? CanLookup(state, reviewer) : definition.Authorization.CanRun(actor, definition.Domain);
        if (!allowed || definition.ResultReview?.CanReview(reviewer, action.Request) != true)
        {
            throw new UnauthorizedAccessException("当前处理人已无权确认这笔业务的结果。");
        }

        var reviewed = action with
        {
            Review = new ManualReview(reviewer, evidenceReference, clock.GetUtcNow())
        };
        var next = state.Replace(reviewed).ApplyReceipt(receipt, lookup: true, clock.GetUtcNow());
        var saved = await journal.TrySaveAsync(next, RunEventKind.Reviewed, token).ConfigureAwait(false);
        return saved ?? await journal.LoadAsync(state.Key, token).ConfigureAwait(false);
    }

    private bool CanReconcile(RunState state, long version, Guid operationId) =>
        state.Version == version && profile.Matches(state.Profile) &&
        state.Status is RunStatus.NeedsReconciliation or RunStatus.WaitingExternal &&
        state.Pending?.Request.OperationId == operationId;

    // 操作键和摘要都对得上，也可能写错了内容。例如，订单金额还须与批准时的报价一致。
    private bool ValidReceipt(WriteAction action, WriteReceipt receipt)
    {
        var request = action.Request;
        var tool = (MutationTool)definition.Tools[request.Tool];
        if (receipt.OperationId != request.OperationId || receipt.RequestDigest != request.Digest())
        {
            return false;
        }

        if (receipt.Outcome != WriteOutcome.Confirmed)
        {
            return true;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(receipt.Value) && tool.Contract.AcceptsOutput(receipt.Value) &&
                tool.Handler.Matches(request, receipt.Value);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 读不懂回执时仍有可能已经下单，不能因此重发。
            return false;
        }
    }
}
