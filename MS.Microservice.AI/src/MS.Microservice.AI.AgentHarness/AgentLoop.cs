using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>一次决策或一次查询各占一步。真实模型的每次发送还会单独计入请求额度。</summary>
public sealed class AgentLoop
{
    private readonly AgentRuntime runtime;

    /// <summary>供本地脚本使用，注册的查询须自行保证只读及数据可见范围。</summary>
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

    public AgentLoop(AgentDefinition definition, AgentIdentity actor, TimeProvider? clock = null)
    {
        if (definition.Tools.Values.Any(tool => tool is MutationTool))
        {
            throw new ArgumentException("写入必须先持久化原请求。请使用 AgentKernel 和持久化存储。", nameof(definition));
        }

        runtime = new AgentRuntime(definition, actor, clock ?? TimeProvider.System);
    }

    /// <summary>每次调用使用独立的观察记录和预算。调用方取消时，未执行的提案不会继续调度。</summary>
    public async Task<AgentRunResult> RunAsync(string goal, CancellationToken cancellationToken = default)
    {
        AgentRuntime.RequireIndependentExecution();
        var state = runtime.Start(goal);
        var progress = new ProgressTracker();
        while (state.StopReason is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state = runtime.Reserve(state, []);
            if (state.StopReason is null)
            {
                state = await runtime.ExecuteAsync(state, progress, [], cancellationToken).ConfigureAwait(false);
            }
        }

        var visible = runtime.CanSeeEvidence(state, []);
        return new AgentRunResult(visible ? state.StopReason.Value : AgentStopReason.AccessDenied,
            visible ? [.. state.Steps] : [])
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
