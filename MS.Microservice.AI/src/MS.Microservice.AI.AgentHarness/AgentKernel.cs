using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>为一个可信身份装配可恢复的运行入口。宿主应从当前认证结果建立身份，不接受模型提供的范围。</summary>
/// <remarks>启动、推进和控制运行前须先结束外层事务。否则业务操作可能已生效，记录操作键的事务却被回滚。</remarks>
public sealed partial class AgentKernel
{
    private readonly AgentDefinition definition;
    private readonly AgentIdentity actor;
    private readonly TimeProvider clock;
    private readonly AgentRuntime runtime;
    private readonly RunProfile profile;
    private readonly IRunStore store;
    private readonly RunJournal journal;

    /// <summary>为宿主已认证的发起人和代理创建运行入口。同一请求键在不同身份或领域下各自独立。</summary>
    /// <remarks>从运行结束起保留私有快照，默认 30 天。<paramref name="retention"/> 须大于零且不超过 3650 天。</remarks>
    public AgentKernel(AgentDefinition definition, AgentIdentity actor, IRunStore store,
        TimeProvider? clock = null, TimeSpan? retention = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(store);
        var keep = retention ?? TimeSpan.FromDays(30);
        if (keep <= TimeSpan.Zero || keep > TimeSpan.FromDays(3650))
        {
            throw new ArgumentOutOfRangeException(nameof(retention));
        }

        this.definition = definition;
        this.actor = actor;
        this.store = store;
        this.clock = clock ?? TimeProvider.System;
        runtime = new AgentRuntime(definition, actor, this.clock);
        profile = RunProfile.Capture(definition);
        journal = new RunJournal(store, this.clock, keep);
    }

    /// <summary>同一请求键只能用于同一目标和输入版本。重复启动不会延长截止时间或重置预算。</summary>
    public Task<RunSnapshot> StartAsync(string requestId, string goal, string inputVersion,
        CancellationToken token = default) => StartCoreAsync(requestId, goal, inputVersion, null, token);

    /// <summary>把请求键绑定到指定版本和内容标识。重复启动不能换资料或延长截止时间。</summary>
    public Task<RunSnapshot> StartWithInputAsync(string requestId, string goal, AgentInputReference input,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return StartCoreAsync(requestId, goal, input.Version, input, token);
    }

    // 先确认能读到原件，再尝试创建。并发启动时以先提交的输入为准，后到的请求只能复用相同的任务。
    private async Task<RunSnapshot> StartCoreAsync(string requestId, string goal, string inputVersion,
        AgentInputReference? input, CancellationToken token)
    {
        AgentRuntime.RequireIndependentExecution();
        ArgumentException.ThrowIfNullOrWhiteSpace(inputVersion);
        var key = Authorize(requestId);
        var initial = new RunState(key, Guid.NewGuid(), inputVersion, profile, runtime.Start(goal))
        {
            Input = input
        };
        await runtime.LoadInputAsync(requestId, input, token).ConfigureAwait(false);
        var state = await journal.TrySaveAsync(initial, RunEventKind.Started, token).ConfigureAwait(false)
            ?? await journal.LoadAsync(key, token).ConfigureAwait(false);
        if (state.Loop.Goal != goal || state.InputVersion != inputVersion || state.Input != input)
        {
            throw new InvalidOperationException("此请求键已绑定其他输入。新任务请使用新的请求键。");
        }

        return Snapshot(state);
    }

    /// <summary>读取当前身份可见的最新进度，不推进运行。运行不存在或已过保留期时抛出 <see cref="KeyNotFoundException"/>。</summary>
    /// <remarks>失去领域访问权或无权查看已成功的结果时抛出 <see cref="UnauthorizedAccessException"/>。</remarks>
    public async Task<RunSnapshot> GetAsync(string requestId, CancellationToken token = default) =>
        Snapshot(await LoadAsync(requestId, token).ConfigureAwait(false));

    /// <summary>读取有权查看的快照及截至该版本的事件，隐藏决定人和凭据指纹。回放不会调用模型、工具或验收器。</summary>
    public async Task<RunReplay> ReplayAsync(string requestId, CancellationToken token = default)
    {
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        var events = await store.ReadEventsAsync(state.Key, state.Version, token).ConfigureAwait(false);
        return new RunReplay(Snapshot(state), [.. events.Select(entry => entry with
        {
            Audit = null
        })]);
    }

    /// <summary>按原运行范围读取脱敏事件，在读取前后分别检查审计资格。快照过期后仍可使用。</summary>
    /// <remarks>核对引用前请检查 <see cref="RunEvent.EvidenceAccepted"/>。仅有查证领取事件时，派发情况仍未知。</remarks>
    public async Task<ImmutableArray<RunEvent>> ReadAuditAsync(string requestId, AgentIdentity auditor,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var key = new RunKey(definition.Domain, actor, requestId);
        if (!SameTenant(auditor) || definition.Authorization is not IAuditAccess access ||
            !access.CanReadAudit(auditor, key))
        {
            throw new UnauthorizedAccessException("当前身份无权查看该运行的审计摘要。");
        }

        var events = await store.ReadEventsAsync(key, long.MaxValue, token).ConfigureAwait(false);
        if (!access.CanReadAudit(auditor, key))
        {
            throw new UnauthorizedAccessException("当前身份无权查看该运行的审计摘要。");
        }

        return events;
    }

    /// <summary>最多发起一次模型或工具调用。准备写入等步骤只改变状态，版本过期或执行权已被领取时只返回当前进度。</summary>
    public Task<RunSnapshot> StepAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        AdvanceAsync(requestId, expectedVersion, run: false, token);

    /// <summary>从指定版本连续推进，直到需要等待、暂停、失去执行权或运行结束。版本不符时只返回当前进度。</summary>
    public Task<RunSnapshot> RunAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        AdvanceAsync(requestId, expectedVersion, run: true, token);

    // 只在入口核对调用方看到的版本。后续每步使用前一步提交的版本，发生冲突就交还控制权。
    private async Task<RunSnapshot> AdvanceAsync(string requestId, long expectedVersion, bool run, CancellationToken token)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (state.Version != expectedVersion || !profile.Matches(state.Profile))
        {
            return Snapshot(state);
        }

        if (state.Status == RunStatus.WaitingApproval && state.Pending!.Approval!.ExpiresAt <= clock.GetUtcNow())
        {
            var expired = await ExpireAsync(state, token).ConfigureAwait(false);
            return Snapshot(expired ?? await LoadAsync(requestId, token).ConfigureAwait(false));
        }

        var original = state.Status == RunStatus.Running
            ? await runtime.LoadInputAsync(requestId, state.Input, token).ConfigureAwait(false) : null;
        while (state.Status == RunStatus.Running)
        {
            token.ThrowIfCancellationRequested();
            var advanced = await AdvanceOnceAsync(state, original, token).ConfigureAwait(false);
            if (advanced is null)
            {
                return await GetAsync(requestId, token).ConfigureAwait(false);
            }

            state = advanced;
            if (!run)
            {
                break;
            }
        }

        return Snapshot(state);
    }

    // 先处理已冻结的写入，再准备上一步的写入提案。未决动作有了结果，才能向模型索取下一个决定。
    private async Task<RunState?> AdvanceOnceAsync(RunState state, AgentInput? original, CancellationToken token)
    {
        if (CheckEvidence(state) is { } unavailable)
        {
            return await StopAsync(state, unavailable, token).ConfigureAwait(false);
        }

        if (state.Pending is { } action)
        {
            return await DispatchAsync(state, action, token).ConfigureAwait(false);
        }

        if (state.Loop.PendingWrite is { } write)
        {
            return await PrepareAsync(state, write, original, token).ConfigureAwait(false);
        }

        var reserved = runtime.Reserve(state.Loop, state.Actions, original);
        if (reserved.StopReason.HasValue)
        {
            return await journal.TrySaveAsync(state.Finish(reserved), RunEventKind.Stopped, token).ConfigureAwait(false);
        }

        var execution = new Execution(Guid.NewGuid(), clock.GetUtcNow(), reserved.PendingRead?.ToolName);
        var claim = state with
        {
            Owner = execution,
            Loop = reserved
        };
        var current = await journal.TryClaimAsync(claim, RunEventKind.Reserved, token).ConfigureAwait(false);
        if (current is null)
        {
            return null;
        }

        if (current.CancelRequested || current.Paused)
        {
            return await SaveResultAsync(current, state.Loop, token).ConfigureAwait(false);
        }

        if (CheckEvidence(current) is { } failure)
        {
            var denied = runtime.Budget.StopBeforeCall(reserved, failure);
            return await SaveResultAsync(current, denied, token).ConfigureAwait(false);
        }

        var progress = ProgressTracker.Restore(reserved.Steps);
        var result = await runtime.ExecuteAsync(reserved, progress, current.Actions, original, token).ConfigureAwait(false);
        return await SaveResultAsync(current, result, token).ConfigureAwait(false);
    }

    private ValueTask<RunState?> StopAsync(RunState state, AgentStopReason reason, CancellationToken token) =>
        journal.TrySaveAsync(state.Finish(state.Loop.Stop(reason)), RunEventKind.Stopped, token);

    // 结果来自领取时的循环，暂停或取消则以提交时的状态为准。
    private Task<RunState?> SaveResultAsync(RunState claim, LoopState result, CancellationToken token) =>
        CompleteAsync(claim, current => current.Finish(result), RunEventKind.Recorded, token);

    // 版本变化时只重新计算如何记账，不重做外调。执行权已转移时返回 null，让调用方读取新进度。
    private async Task<RunState?> CompleteAsync(RunState claim, Func<RunState, RunState> apply,
        RunEventKind kind, CancellationToken token, bool? lookupDispatched = null)
    {
        var current = claim;
        while (current.Owner == claim.Owner)
        {
            var saved = await journal.TrySaveAsync(apply(current), kind, token, claim.Owner, lookupDispatched)
                .ConfigureAwait(false);
            if (saved is not null)
            {
                return saved;
            }

            current = await journal.LoadAsync(claim.Key, token).ConfigureAwait(false);
        }

        return null;
    }

    private ValueTask<RunState> LoadAsync(string requestId, CancellationToken token) =>
        journal.LoadAsync(Authorize(requestId), token);

    // 每次进入都重新检查领域权限。请求方只能提供请求号，不能指定要访问的租户或身份。
    private RunKey Authorize(string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (!definition.Authorization.CanRun(actor, definition.Domain))
        {
            throw new UnauthorizedAccessException("当前身份无权访问该领域。");
        }

        return new RunKey(definition.Domain, actor, requestId);
    }

    private AgentStopReason? CheckEvidence(RunState state) => runtime.CheckEvidence(state.Loop, state.Actions);

    // 失去任一历史证据的读权后只返回进度。已成功的运行直接拒绝读取，恢复权限后仍可取得原结果。
    private RunSnapshot Snapshot(RunState state)
    {
        var compatible = profile.Matches(state.Profile);
        var status = compatible || state.Loop.StopReason.HasValue ? state.Status : RunStatus.Incompatible;
        var visible = CheckEvidence(state) is null;
        if (!visible && state.Status == RunStatus.Succeeded)
        {
            throw new UnauthorizedAccessException("当前身份无权读取该结果所依据的证据。");
        }

        return new RunSnapshot(state.Id, state.Version, visible ? state.Loop.Goal : string.Empty, state.InputVersion,
            state.Profile.Version, status, state.Loop.StopReason, state.Loop.Deadline, state.Profile.Limits,
            state.Loop.Usage, state.Owner?.Id, visible ? [.. state.Loop.Steps] : [],
            state.Paused, state.CancelRequested, visible ? [.. state.Actions] : []);
    }
}
