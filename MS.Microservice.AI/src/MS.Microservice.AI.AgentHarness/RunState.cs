using System.Collections.Immutable;
using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

internal sealed record ToolVersion(string Name, string Version, string Type);

internal sealed record RunProfile(
    string Version,
    string? Route,
    decimal? RequestCost,
    AgentLimits Limits,
    ImmutableArray<ToolVersion> Tools)
{
    internal static RunProfile Capture(AgentDefinition definition) => new(
        definition.Version, definition.Model?.Route, definition.Model?.MaxRequestCost, definition.Limits,
        [.. definition.Tools.Values.OrderBy(t => t.Contract.Name, StringComparer.Ordinal)
            .Select(t => new ToolVersion(t.Contract.Name, t.Contract.Version, t.GetType().Name))]);

    internal bool Matches(RunProfile other) => Version == other.Version && Route == other.Route &&
        RequestCost == other.RequestCost && Limits == other.Limits && Tools.SequenceEqual(other.Tools);
}

internal sealed record Execution(Guid Id, DateTimeOffset StartedAt, string? Tool);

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
    internal RunStatus Status => Loop.StopReason switch
    {
        AgentStopReason.Accepted => RunStatus.Succeeded,
        AgentStopReason.Cancelled => RunStatus.Cancelled,
        not null => RunStatus.Failed,
        _ when Owner is not null => RunStatus.Executing,
        _ when Paused => RunStatus.Paused,
        _ => RunStatus.Running
    };

    internal RunState Finish(LoopState result) => this with
    {
        Owner = null,
        Loop = CancelRequested ? result.Stop(AgentStopReason.Cancelled) : result
    };

    internal RunEvent CreateEvent(RunEventKind kind, DateTimeOffset now, Execution? execution)
    {
        var tool = Profile.Tools.FirstOrDefault(t => t.Name == execution?.Tool);
        var evidence = Loop.Steps.LastOrDefault() is DecisionStep { Proposal: SubmitAnswer answer }
            && !answer.EvidenceSteps.IsDefault ? answer.EvidenceSteps : ImmutableArray<int>.Empty;
        return new RunEvent(Version, Id, now, kind, Status, Profile.Version, Profile.Route, Loop.Steps.Count,
            execution?.Id, tool?.Name, tool?.Version, Loop.Usage, Loop.StopReason,
            execution is null ? null : now - execution.StartedAt, evidence);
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
        if (state is null || state.Key != key || state.Version != row.Version)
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
