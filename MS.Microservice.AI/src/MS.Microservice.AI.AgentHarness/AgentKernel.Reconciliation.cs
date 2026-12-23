using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    /// <summary>只按原请求查证一次，不在本次调用中重发。查证次数、到期时间独立于正常任务预算。</summary>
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

    /// <summary>可信宿主按原发起人定位运行。即便发起人已离职，核对人也只能取得未决操作的标识和进度。</summary>
    public async Task<ReconciliationTicket> GetReconciliationAsync(string requestId, AgentIdentity inspector,
        CancellationToken token = default)
    {
        var state = await LoadForInspectionAsync(requestId, inspector, token).ConfigureAwait(false);
        return Ticket(state, state.Pending!.Request.OperationId);
    }

    /// <summary>按原键查询一次。核对成功也不会代替发起人继续决策、申请审批或重发。</summary>
    public async Task<ReconciliationTicket> ReconcileAsAsync(string requestId, AgentIdentity inspector,
        ReconciliationTicket ticket, CancellationToken token = default)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadForInspectionAsync(requestId, inspector, token).ConfigureAwait(false);
        RequireCurrentTicket(state, ticket);
        var result = await LookupAsync(state, inspector, token).ConfigureAwait(false);
        return Ticket(result, ticket.OperationId);
    }

    /// <summary>提交人工核实结论时，还要独立检查核实资格、回执摘要和操作键。</summary>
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

    // 发起人只用于定位原运行。核对人按当前操作单独授权，即使发起人已被禁用也可查证。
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

    // 核实操作归属和工具版本后再询问策略，防止把别的运行或旧契约下的请求交给当前处理器。
    private bool CanLookup(RunState state, AgentIdentity inspector)
    {
        if (!SameTenant(inspector) || state.Pending?.Request is not { } request ||
            request.RunId != state.Id || request.Scope != state.Key ||
            !definition.Tools.TryGetValue(request.Tool, out var tool) || tool is not MutationTool ||
            request.ToolVersion != tool.Contract.Version)
        {
            return false;
        }

        // 旧策略只保留原发起人在原权限范围内的查询能力，不会因此获得跨身份访问权。
        return definition.Authorization is IReconciliationAccess access
            ? access.CanReconcile(inspector, request)
            : inspector == actor && CheckEvidence(state) is null &&
                definition.CheckWrite(actor, new WriteTool(request.Tool, request.Argument)) is null;
    }

    // 查证消耗独立的次数和时间窗口。未到唤醒时间不扣次数，额度耗尽也不能推断原操作未生效。
    private async ValueTask<RunState> LookupAsync(RunState state, AgentIdentity inspector, CancellationToken token)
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
                state = await journal.TrySaveAsync(expired, RunEventKind.LookupRecorded, token, lookupDispatched: false)
                    .ConfigureAwait(false)
                    ?? await journal.LoadAsync(state.Key, token).ConfigureAwait(false);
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
        var result = await IssueAsync(reserved, inspector, token).ConfigureAwait(false);
        return result ?? await journal.LoadAsync(state.Key, token).ConfigureAwait(false);
    }

    /// <summary>宿主核实处理人身份与外部凭据后提交结论。只接受已生效或确定未生效，不能借此批准新的写入。</summary>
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

        // 加载资料期间任一资格都可能被收回。普通入口重新核对发起人权限，独立入口只核对处理人的查证权。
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

    // 键与摘要只证明回执指向原请求。确认生效时还必须由领域核对实际写入的内容。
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
            // 解析失败只说明回执不能作为证据，无法据此断定下游没有提交。
            return false;
        }
    }
}
