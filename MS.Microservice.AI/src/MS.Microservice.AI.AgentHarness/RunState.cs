using System.Collections.Immutable;
using System.Text.Json;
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

    internal RunState Interrupt()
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

    internal RunEvent CreateEvent(RunEventKind kind, DateTimeOffset now, Execution? execution)
    {
        var action = kind is RunEventKind.Prepared or RunEventKind.WriteReserved or RunEventKind.WriteRecorded
            or RunEventKind.LookupReserved or RunEventKind.LookupRecorded or RunEventKind.Reviewed
            or RunEventKind.ApprovalRequested or RunEventKind.ApprovalDecided or RunEventKind.ApprovalExpired
            or RunEventKind.TargetReserved or RunEventKind.TargetRecorded
            ? Actions.LastOrDefault() : Pending;
        var tool = Profile.Tools.FirstOrDefault(t => t.Name == (execution?.Tool ?? action?.Request.Tool));
        var evidence = Loop.Steps.LastOrDefault() is DecisionStep { Proposal: SubmitAnswer answer }
            && !answer.EvidenceSteps.IsDefault ? answer.EvidenceSteps : ImmutableArray<int>.Empty;
        return new RunEvent(Version, Id, now, kind, Status, Profile.Version, Profile.Route, Loop.Steps.Count,
            execution?.Id, tool?.Name, tool?.Version, Loop.Usage, Loop.StopReason,
            execution is null ? null : now - execution.StartedAt, evidence,
            action?.Request.OperationId, action?.Status, action?.Attempts ?? 0, action?.Lookups ?? 0,
            action?.Approval?.ApprovalId, action?.Approval?.Choice)
        {
            Audit = kind switch
            {
                RunEventKind.ApprovalDecided when action?.Approval?.Reviewer is { } reviewer =>
                    DecisionAudit.Create(Key.Domain, reviewer, true),
                RunEventKind.Reviewed when action?.Review is { } review =>
                    DecisionAudit.Create(Key.Domain, review.Reviewer, true, review.EvidenceReference),
                RunEventKind.LookupReserved when execution?.Inspector is { } inspector =>
                    DecisionAudit.Create(Key.Domain, inspector, true),
                _ when Loop.StopReason == AgentStopReason.AccessDenied =>
                    DecisionAudit.Create(Key.Domain, Key.Actor, false),
                _ => null
            }
        };
    }
}

/// <summary>序列化和版本检查集中在这里，存储适配器不用理解领域数据。</summary>
internal sealed class RunJournal(IRunStore store, TimeProvider clock, TimeSpan retention)
{
    internal async ValueTask<RunState> LoadAsync(RunKey key, CancellationToken token)
    {
        var row = await store.ReadAsync(key, token).ConfigureAwait(false);
        if (row is null || row.ExpiresAt <= clock.GetUtcNow())
        {
            throw new KeyNotFoundException("运行不存在或已超过保留期。");
        }

        var state = JsonSerializer.Deserialize<RunState>(row.Payload);
        if (state is null || state.Key != key || state.Version != row.Version ||
            state.Input is { } input && input.Version != state.InputVersion)
        {
            throw new InvalidDataException("运行快照与请求范围或版本不一致。");
        }

        return state;
    }

    internal async ValueTask<RunState?> TrySaveAsync(RunState state, RunEventKind kind,
        CancellationToken token, Execution? completed = null)
    {
        var now = clock.GetUtcNow();
        var next = state with
        {
            Version = checked(state.Version + 1)
        };
        var entry = next.CreateEvent(kind, now, completed ?? next.Owner);
        // 未完成的动作仍可能需要核对。只有运行结束后才开始计算恢复资料的保留期。
        var row = new StoredRun(next.Version, JsonSerializer.Serialize(next),
            next.Loop.StopReason.HasValue ? now + retention : null);
        return await store.TryCommitAsync(next.Key, state.Version, row, entry, token).ConfigureAwait(false) ? next : null;
    }
}
