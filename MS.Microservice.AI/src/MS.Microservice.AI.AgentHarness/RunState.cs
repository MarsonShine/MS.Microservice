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
    // 按工具名排序，避免宿主重启时仅仅换了注册顺序，就无法继续原任务。
    internal static RunProfile Capture(AgentDefinition definition) => new(
        definition.Version, definition.Model?.Route, definition.Model?.MaxRequestCost, definition.Required is not null,
        definition.Limits,
        [.. definition.Tools.Values.OrderBy(t => t.Contract.Name, StringComparer.Ordinal)
            .Select(t => new ToolVersion(t.Contract.Name, t.Contract.Version, t.GetType().Name,
                (t as MutationTool)?.Policy, (t as ApprovalTool)?.ValidFor, (t as QueryTool)?.Timeout))],
        definition.LoadInput is not null, definition.SelectEvidence is not null, definition.MaxContextCharacters);

    // 只能比较配置值，无法识别回调里的业务规则是否改过。更改验收逻辑或提示词后，宿主需要更新领域版本。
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
    bool CancelRequested = false,
    [property: System.Text.Json.Serialization.JsonIgnore] ApprovalWait? Wait = null)
{
    public AgentInputReference? Input
    {
        get; init;
    }

    public ImmutableList<WriteAction> Actions { get; init; } = [];

    // 上一笔写入有了明确结果才能追加下一笔，所以只需检查最后一笔。
    internal WriteAction? Pending => Actions.LastOrDefault() is
    { Status: not (WriteStatus.Confirmed or WriteStatus.Rejected or WriteStatus.Superseded) } action ? action : null;

    // 请求可能已经送达下游。即使用户取消了任务，也要先查清这笔写入是否生效。
    internal bool NeedsEvidence => Pending?.Status is WriteStatus.Sending or WriteStatus.Uncertain or WriteStatus.Pending;

    internal RunState Replace(WriteAction action) => this with { Actions = Actions.SetItem(Actions.Count - 1, action) };

    // 有进程正在执行时，其他进程不能接手同一步。写入结果还没查清时，要先提醒调用方核对，即使用户已经要求暂停或取消。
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

    // 这一步虽已结束，写入结果却可能还没查清。这时先记住用户的取消请求，等核对完再把任务标为已取消。
    internal RunState Finish(LoopState result) => this with
    {
        Owner = null,
        Loop = CancelRequested && !NeedsEvidence ? result.Stop(AgentStopReason.Cancelled) : result
    };

    // 当前状态下无法执行的命令返回 null，不为它追加事件。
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
            // 原进程可能在下单后、保存回执前退出。恢复时先用原操作键查单。
            return Replace(write with
            {
                Status = WriteStatus.Uncertain
            }).Finish(Loop);
        }

        return Finish(Loop);
    }

    // 批准只允许进入下一步检查，拒绝则直接结束任务。
    internal RunState RecordApproval(WriteAction action, AgentIdentity reviewer, ApprovalChoice choice, DateTimeOffset now)
    {
        var approved = choice == ApprovalChoice.Approve;
        var next = Replace(action with
        {
            Status = approved ? WriteStatus.Approved : WriteStatus.Rejected,
            Approval = action.Approval! with
            {
                Reviewer = reviewer,
                Choice = choice,
                DecidedAt = now
            }
        });
        return approved ? next : next.Finish(Loop.Stop(AgentStopReason.ApprovalDeclined));
    }

    // 核对目标期间批准可能已过期，审批人也可能已失去权限。即使目标没变，此时也不能写入。
    internal RunState RecordTarget(WriteAction action, TargetVerdict verdict, AgentStopReason? failure)
    {
        if (failure.HasValue)
        {
            return Finish(Loop.Stop(failure.Value));
        }

        return verdict switch
        {
            TargetVerdict.Current => Replace(action with { Status = WriteStatus.Ready }).Finish(Loop),
            TargetVerdict.Changed => Supersede(action),
            _ => Replace(action with { Status = WriteStatus.Rejected }).Finish(Loop.Stop(AgentStopReason.TargetBlocked))
        };
    }

    // 把发送记录、工具次数和批准的使用时间一起保存，防止重启后重复使用同一次批准。
    // 即使用原操作键重试，查询期限也从首次发送时算起。
    internal RunState ReserveWrite(WriteAction action, TimeSpan lookupWindow, DateTimeOffset now, Execution owner)
    {
        var sending = action with
        {
            Status = WriteStatus.Sending,
            Attempts = action.Attempts + 1,
            LookupUntil = action.Attempts == 0 ? now + lookupWindow : action.LookupUntil,
            Approval = action.Approval is { } grant ? grant with
            {
                ConsumedAt = now
            } : null
        };
        return Replace(sending) with
        {
            Owner = owner,
            Loop = AgentBudget.ReserveTool(Loop)
        };
    }

    // 这次没发出查询，可以退回一次查询额度。原写入是否成功仍然未知。
    internal RunState SkipLookup()
    {
        var action = Pending!;
        return Replace(action with
        {
            Status = WriteStatus.Uncertain,
            Lookups = action.Lookups - 1
        }).Finish(Loop);
    }

    // 确认请求未发出后，撤销这次尝试的计数，退回一次工具调用额度。保留原请求和操作键，避免恢复时重复下单。
    internal RunState SkipWrite(AgentStopReason? reason, ApprovalRecord? replacement)
    {
        var action = Pending!;
        var loop = AgentBudget.ReleaseTool(Loop);
        var next = Replace(action with
        {
            Status = replacement is null ? WriteStatus.Ready : WriteStatus.WaitingApproval,
            Attempts = action.Attempts - 1,
            Approval = replacement ?? action.Approval
        });
        return next.Finish(reason.HasValue ? loop.Stop(reason.Value) : loop);
    }

    // 即使查明原请求没有生效，也不能一律重发。
    // 只有不需要审批、未经人工裁定、没有取消且仍在幂等期内的请求，才能用原操作键重试。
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

    // 目标变了，原批准不能用于新版本。留下旧记录供审计，让下一步重新查询并申请审批。
    private RunState Supersede(WriteAction action)
    {
        var changed = new TargetChangedStep(Loop.Steps.Count + 1, action.Request.OperationId);
        var loop = Loop.Append(changed, feedback: "目标版本已变化，请重新查询并按最新资料申请审批。");
        return Replace(action with
        {
            Status = WriteStatus.Superseded
        }).Finish(loop);
    }

    // 快照清理后仍能查到这些事件。工具名只取注册过的名称，证据步号只记录最终答案实际采用的那一组。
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
                // 此时只能证明核对人有权查询。要判断是否真的发出了查询，还得看同一执行标识下的完成记录。
                RunEventKind.Interrupted or RunEventKind.LookupReserved when execution?.Inspector is { } inspector =>
                    DecisionAudit.Create(Key.Domain, inspector, true),
                _ when Loop.StopReason == AgentStopReason.AccessDenied =>
                    DecisionAudit.Create(Key.Domain, Key.Actor, false),
                _ => null
            }
        };
    }
}
