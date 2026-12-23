using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>管理任务的执行进度，让宿主重启后可以从上次保存的位置继续。</summary>
/// <remarks>启动、推进或控制任务前，请先结束外层事务。否则，业务系统可能已经收到订单，本地事务回滚后却找不到这笔订单的操作键。</remarks>
public sealed partial class AgentKernel
{
    private readonly AgentDefinition definition;
    private readonly AgentIdentity actor;
    private readonly TimeProvider clock;
    private readonly AgentRuntime runtime;
    private readonly RunProfile profile;
    private readonly IRunStore store;
    private readonly RunJournal journal;

    /// <summary>使用宿主已认证的发起人和代理身份创建内核。</summary>
    /// <remarks>请从登录信息取得身份，不能让模型指定租户或发起人。不同领域或身份可以使用相同的请求号。
    /// 任务结束后默认保留快照 30 天。自定义的 <paramref name="retention"/> 须大于零且不超过 3650 天。</remarks>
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

    /// <summary>创建任务并返回初始进度，或返回同一请求上次保存的进度。</summary>
    /// <remarks>重复调用时，目标和输入版本必须与首次请求一致，否则抛出 <see cref="InvalidOperationException"/>。原有预算和截止时间不变。</remarks>
    public Task<RunSnapshot> StartAsync(string requestId, string goal, string inputVersion,
        CancellationToken token = default) => StartCoreAsync(requestId, goal, inputVersion, null, token);

    /// <summary>用指定版本的资料启动任务，或读取同一请求已有的进度。</summary>
    /// <remarks>重复调用时会重新核对原文。即使版本号相同，资料内容变了也不能沿用原请求号。</remarks>
    public Task<RunSnapshot> StartWithInputAsync(string requestId, string goal, AgentInputReference input,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return StartCoreAsync(requestId, goal, input.Version, input, token);
    }

    // 两个进程可能同时启动同一请求。以先保存成功的任务为准，再检查另一个进程传来的目标和资料是否一致。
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

    /// <summary>读取任务的最新进度，不执行下一步。</summary>
    /// <exception cref="KeyNotFoundException">任务不存在，或快照已过期。</exception>
    /// <exception cref="UnauthorizedAccessException">当前身份无权访问该领域，或无权查看已完成的答案。</exception>
    public async Task<RunSnapshot> GetAsync(string requestId, CancellationToken token = default) =>
        Snapshot(await LoadAsync(requestId, token).ConfigureAwait(false));

    /// <summary>读取当前可见的快照和截至该版本的事件，供宿主回放任务经过。</summary>
    /// <remarks>回放不会调用模型、工具或验收器。需要核实谁作出了决定时，请使用 <see cref="ReadAuditAsync"/>。</remarks>
    public async Task<RunReplay> ReplayAsync(string requestId, CancellationToken token = default)
    {
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        var events = await store.ReadEventsAsync(state.Key, state.Version, token).ConfigureAwait(false);
        return new RunReplay(Snapshot(state), [.. events.Select(entry => entry with
        {
            Audit = null
        })]);
    }

    /// <summary>以审计员身份读取任务的事件摘要，快照过期后仍可查询。</summary>
    /// <remarks>读取前后都会检查审计权限。只有 <see cref="RunEvent.EvidenceAccepted"/> 为 true 时，列出的步骤才是最终答案采用的证据。</remarks>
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

    /// <summary>将任务向前推进一步，返回最新进度。</summary>
    /// <remarks>一步最多调用一次模型或工具。例如，准备订单只保存待提交的内容，不会下单。
    /// 请传入上次读到的版本。如果版本已变或已有其他进程在执行，只返回当前进度。</remarks>
    public Task<RunSnapshot> StepAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        AdvanceAsync(requestId, expectedVersion, run: false, token);

    /// <summary>从指定版本开始连续执行，直到任务结束、暂停、需要等待或遇到并发冲突。</summary>
    /// <remarks>版本不符时只返回当前进度。请根据返回的状态判断下一步，例如等待审批时应先处理审批申请。</remarks>
    public Task<RunSnapshot> RunAsync(string requestId, long expectedVersion, CancellationToken token = default) =>
        AdvanceAsync(requestId, expectedVersion, run: true, token);

    // 只用调用方提供的版本检查第一步。此后沿用每一步保存成功的版本，避免覆盖其他进程刚提交的更改。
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

    // 保存写入请求后，最后一步仍是写入提案。先查找已保存的请求，避免为同一笔业务再生成一个操作键。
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

    // 执行期间用户可能暂停或取消任务。保存结果时要保留这两个标记。
    private Task<RunState?> SaveResultAsync(RunState claim, LoopState result, CancellationToken token) =>
        CompleteAsync(claim, current => current.Finish(result), RunEventKind.Recorded, token);

    // 保存结果时遇到版本冲突，可以重新尝试保存，不能再调用一次工具。
    // 如果另一进程已经接手，就返回 null，让调用方重读进度。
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

    // 请求号只在当前领域和身份下有效。每次访问都要重新检查权限，防止用户被禁用后仍能继续操作。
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

    // 用户失去任一条证据的查看权限后，隐藏任务内容。已成功的任务还要拒绝读取答案，直到权限恢复。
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
