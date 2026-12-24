using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>在内存中执行只读任务，每次调用都从头开始。</summary>
/// <remarks>模型重试仍算同一次决策，但每次尝试都要占用一步和一次请求额度。</remarks>
public sealed class AgentLoop
{
    private readonly AgentRuntime runtime;

    /// <summary>为本地脚本创建执行循环，由查询工具自行限制数据访问范围并保证只读。</summary>
    public AgentLoop(
        IDecisionSource decisions,
        IEnumerable<IReadOnlyTool> tools,
        IGoalVerifier verifier,
        int maxSteps)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSteps);
        ArgumentNullException.ThrowIfNull(decisions);
        var queries = tools.Select(tool => new QueryTool(
            new ToolContract(tool.Name, "1", tool.Name, _ => true, _ => true), tool));
        var limits = new AgentLimits(maxSteps, maxSteps, 0, maxSteps, Timeout.InfiniteTimeSpan);
        var definition = new AgentDefinition("local", "1", limits, new LocalAccess(), verifier, queries, decisions);
        runtime = new AgentRuntime(definition, new AgentIdentity("local", "local", "local"), TimeProvider.System);
    }

    /// <summary>为指定用户创建只读任务循环，进度只保存在内存里。</summary>
    /// <exception cref="ArgumentException">定义中包含写入工具。需要写入时请改用 <see cref="AgentKernel"/> 保存进度。</exception>
    public AgentLoop(AgentDefinition definition, AgentIdentity actor, TimeProvider? clock = null)
    {
        if (definition.Tools.Values.Any(tool => tool is MutationTool))
        {
            throw new ArgumentException("写入必须先持久化原请求。请使用 AgentKernel 和持久化存储。", nameof(definition));
        }

        runtime = new AgentRuntime(definition, actor, clock ?? TimeProvider.System);
    }

    /// <summary>执行一次只读任务并返回结果，每次调用单独计算预算。</summary>
    /// <remarks>调用方取消后，内核不会再调用尚未执行的工具。</remarks>
    public Task<AgentRunResult> RunAsync(string goal, CancellationToken cancellationToken = default) =>
        RunCoreAsync(string.Empty, goal, null, cancellationToken);

    /// <summary>读取指定版本的资料并执行一次只读任务。</summary>
    /// <remarks>请求号用于查找资料。再次使用同一个请求号仍会从头执行。</remarks>
    public Task<AgentRunResult> RunWithInputAsync(string requestId, string goal, AgentInputReference input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return RunCoreAsync(requestId, goal, input, cancellationToken);
    }

    // 即使查询时有权读取，也要在返回前再检查一次，避免把刚刚失去查看权限的资料交给调用方。
    private async Task<AgentRunResult> RunCoreAsync(string requestId, string goal, AgentInputReference? input,
        CancellationToken cancellationToken)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = runtime.Start(goal);
        if (runtime.CheckEvidence(state, []) is { } denied)
        {
            return new AgentRunResult(denied, []);
        }

        var original = await runtime.LoadInputAsync(requestId, input, cancellationToken).ConfigureAwait(false);
        var progress = new ProgressTracker();
        while (state.StopReason is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state = runtime.Reserve(state, [], original);
            if (state.StopReason is null)
            {
                state = await runtime.ExecuteAsync(state, progress, [], original, cancellationToken).ConfigureAwait(false);
            }
        }

        var failure = runtime.CheckEvidence(state, []);
        return new AgentRunResult(failure ?? state.StopReason.Value, failure is null ? [.. state.Steps] : [])
        {
            Usage = state.Usage
        };
    }

    private sealed class LocalAccess : IAgentAuthorization
    {
        public bool CanRun(AgentIdentity actor, string domain) => true;
        public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => true;
    }
}
