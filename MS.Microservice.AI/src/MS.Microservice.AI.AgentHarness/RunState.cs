using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

internal sealed record ToolVersion(string Name, string Version, string Type, WritePolicy? Policy,
    TimeSpan? ApprovalLifetime, TimeSpan? ReadTimeout);

internal sealed record RunProfile(
    string Version,
    string? Route,
    decimal? RequestCost,
    bool HasRequiredStep,
    AgentLimits Limits,
    ImmutableArray<ToolVersion> Tools,
    bool HasInput = false,
    bool HasSelection = false,
    int? MaxContextCharacters = null)
{
    internal static RunProfile Capture(AgentDefinition definition) => new(
        definition.Version, definition.Model?.Route, definition.Model?.MaxRequestCost, definition.Required is not null,
        definition.Limits,
        [.. definition.Tools.Values.OrderBy(t => t.Contract.Name, StringComparer.Ordinal)
            .Select(t => new ToolVersion(t.Contract.Name, t.Contract.Version, t.GetType().Name,
                (t as MutationTool)?.Policy, (t as ApprovalTool)?.ValidFor, (t as QueryTool)?.Timeout))],
        definition.LoadInput is not null, definition.SelectEvidence is not null, definition.MaxContextCharacters);

    internal bool Matches(RunProfile other) => Version == other.Version && Route == other.Route &&
        RequestCost == other.RequestCost && HasRequiredStep == other.HasRequiredStep &&
        HasInput == other.HasInput && HasSelection == other.HasSelection &&
        MaxContextCharacters == other.MaxContextCharacters && Limits == other.Limits && Tools.SequenceEqual(other.Tools);
}

internal sealed record Execution(Guid Id, DateTimeOffset StartedAt, string? Tool, AgentIdentity? Inspector = null);

internal sealed record RunState(
    RunKey Key,
    Guid Id,
    string InputVersion,
    RunProfile Profile,
    LoopState Loop,
    long Version = 0,
    Execution? Owner = null,
    bool Paused = false,
    bool CancelRequested = false)
{
    public AgentInputReference? Input
    {
        get; init;
    }

    public ImmutableList<WriteAction> Actions { get; init; } = [];

    internal WriteAction? Pending => Actions.LastOrDefault() is
    { Status: not (WriteStatus.Confirmed or WriteStatus.Rejected or WriteStatus.Superseded) } action ? action : null;

    internal bool NeedsEvidence => Pending?.Status is WriteStatus.Sending or WriteStatus.Uncertain or WriteStatus.Pending;

    internal RunState Replace(WriteAction action) => this with { Actions = Actions.SetItem(Actions.Count - 1, action) };

    // 有执行者时不能另领任务。外部结果未明时要先核对，核清后才处理暂停或取消。
    internal RunStatus Status => Loop.StopReason switch
    {
        AgentStopReason.Accepted => RunStatus.Succeeded,
        AgentStopReason.Cancelled => RunStatus.Cancelled,
        not null => RunStatus.Failed,
        _ when Owner is not null => RunStatus.Executing,
        _ when Pending?.Status == WriteStatus.Pending => RunStatus.WaitingExternal,
        _ when NeedsEvidence => RunStatus.NeedsReconciliation,
        _ when Paused => RunStatus.Paused,
        _ when Pending?.Status == WriteStatus.WaitingApproval => RunStatus.WaitingApproval,
        _ => RunStatus.Running
    };

    internal RunState Finish(LoopState result) => this with
    {
        Owner = null,
        Loop = CancelRequested && !NeedsEvidence ? result.Stop(AgentStopReason.Cancelled) : result
    };

    // 返回 null 表示当前状态不接受该命令，无需追加事件。取消不能抹去已经发出的写入。
    internal RunState? ApplyControl(RunEventKind kind, Guid? executionId, DateTimeOffset now)
    {
        if (Loop.StopReason.HasValue)
        {
            return null;
        }

        return kind switch
        {
            RunEventKind.PauseRequested when CanPause => this with { Paused = true },
            RunEventKind.Resumed when Status == RunStatus.Paused && Loop.Deadline <= now =>
                Finish(Loop.Stop(AgentStopReason.DeadlineReached)),
            RunEventKind.Resumed when Status == RunStatus.Paused => this with { Paused = false },
            RunEventKind.CancelRequested when !CancelRequested && Owner is null && !NeedsEvidence =>
                Finish(Loop.Stop(AgentStopReason.Cancelled)),
            RunEventKind.CancelRequested when !CancelRequested => this with { CancelRequested = true },
            RunEventKind.Interrupted when Owner is not null && Owner.Id == executionId => Interrupt(),
            _ => null
        };
    }

    private bool CanPause => !Paused && !CancelRequested &&
        Status is RunStatus.Running or RunStatus.Executing or RunStatus.WaitingExternal or RunStatus.NeedsReconciliation;

    private RunState Interrupt()
    {
        if (Pending is { Status: WriteStatus.Sending } write)
        {
            // 即使没有回执，下游也可能已经提交。恢复时先按原操作标识查证。
            return Replace(write with
            {
                Status = WriteStatus.Uncertain
            }).Finish(Loop);
        }

        return Finish(Loop);
    }

    internal RunState ApplyReceipt(WriteReceipt? receipt, bool lookup, DateTimeOffset now)
    {
        var action = Pending! with
        {
            CheckAfter = null
        };
        var request = action.Request;
        var loop = Loop;
        var outcome = receipt?.Outcome ?? WriteOutcome.Unknown;
        switch (outcome)
        {
            case WriteOutcome.TargetChanged when action.Approval is not null:
                return Supersede(action);

            case WriteOutcome.Confirmed:
                var fact = new WriteObservation(loop.Steps.Count + 1, request.OperationId, request.Tool,
                    request.ToolVersion, receipt!.Value!, action.Approval?.ApprovalId);
                return Replace(action with
                {
                    Status = WriteStatus.Confirmed
                }).Finish(loop.Append(fact));

            case WriteOutcome.Rejected:
                return Replace(action with
                {
                    Status = WriteStatus.Rejected
                })
                    .Finish(loop.Stop(AgentStopReason.WriteRejected));

            case WriteOutcome.NotApplied when lookup:
                if (action.Review is not null || action.Approval is not null ||
                    CancelRequested || now >= action.RetryUntil)
                {
                    var reason = action.Review is not null || action.Approval is not null
                        ? AgentStopReason.WriteRejected : AgentStopReason.IdempotencyExpired;
                    return Replace(action with
                    {
                        Status = WriteStatus.Rejected
                    }).Finish(loop.Stop(reason));
                }

                return Replace(action with
                {
                    Status = WriteStatus.Ready
                }).Finish(loop);

            case WriteOutcome.Pending when receipt!.CheckAfter is { } wake && wake > now
                && wake <= action.LookupUntil:
                return Replace(action with
                {
                    Status = WriteStatus.Pending,
                    CheckAfter = wake
                }).Finish(loop);

            default:
                return Replace(action with
                {
                    Status = WriteStatus.Uncertain
                }).Finish(loop);
        }
    }

    internal RunState Supersede(WriteAction action)
    {
        var changed = new TargetChangedStep(Loop.Steps.Count + 1, action.Request.OperationId);
        var loop = Loop.Append(changed, feedback: "目标版本已变化，请重新查询并按最新资料申请审批。");
        return Replace(action with
        {
            Status = WriteStatus.Superseded
        }).Finish(loop);
    }

    // 摘要会比私有快照保留更久。工具名取自注册表，引用只在记录最终验收时写入一次。
    internal RunEvent CreateEvent(RunEventKind kind, DateTimeOffset now, Execution? execution, bool? lookupDispatched)
    {
        var action = kind is RunEventKind.Prepared or RunEventKind.WriteReserved or RunEventKind.WriteRecorded
            or RunEventKind.LookupReserved or RunEventKind.LookupRecorded or RunEventKind.Reviewed
            or RunEventKind.ApprovalRequested or RunEventKind.ApprovalDecided or RunEventKind.ApprovalExpired
            or RunEventKind.TargetReserved or RunEventKind.TargetRecorded
            ? Actions.LastOrDefault() : Pending;
        var tool = Profile.Tools.FirstOrDefault(t => t.Name == (execution?.Tool ?? action?.Request.Tool));
        var evidence = kind == RunEventKind.Recorded && Loop.StopReason == AgentStopReason.Accepted &&
            Loop.Steps.LastOrDefault() is DecisionStep { Proposal: SubmitAnswer answer, Verification.Verdict: GoalVerdict.Accepted } &&
            !answer.EvidenceSteps.IsDefaultOrEmpty ? answer.EvidenceSteps : ImmutableArray<int>.Empty;
        return new RunEvent(Version, Id, now, kind, Status, Profile.Version, Profile.Route, Loop.Steps.Count,
            execution?.Id, tool?.Name, tool?.Version, Loop.Usage, Loop.StopReason,
            execution is null ? null : now - execution.StartedAt, evidence,
            action?.Request.OperationId, action?.Status, action?.Attempts ?? 0, action?.Lookups ?? 0,
            action?.Approval?.ApprovalId, action?.Approval?.Choice)
        {
            EvidenceAccepted = !evidence.IsEmpty,
            LookupDispatched = lookupDispatched,
            Audit = kind switch
            {
                RunEventKind.ApprovalDecided when action?.Approval?.Reviewer is { } reviewer =>
                    DecisionAudit.Create(Key.Domain, reviewer, true),
                RunEventKind.Reviewed when action?.Review is { } review =>
                    DecisionAudit.Create(Key.Domain, review.Reviewer, true, review.EvidenceReference),
                // 领取时的授权只证明当时具备资格。是否真的查证要看同一执行标识的完成记录。
                RunEventKind.Interrupted or RunEventKind.LookupReserved when execution?.Inspector is { } inspector =>
                    DecisionAudit.Create(Key.Domain, inspector, true),
                _ when Loop.StopReason == AgentStopReason.AccessDenied =>
                    DecisionAudit.Create(Key.Domain, Key.Actor, false),
                _ => null
            }
        };
    }
}
