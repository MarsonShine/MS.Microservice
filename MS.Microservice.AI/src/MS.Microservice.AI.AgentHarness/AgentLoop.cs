using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>在内存中执行只读任务。模型重试会占用新的步骤和请求额度，仍属于同一次决策。</summary>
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

    /// <summary>为指定身份创建只读的内存入口。定义中含有写工具时抛出 <see cref="ArgumentException"/>。</summary>
    public AgentLoop(AgentDefinition definition, AgentIdentity actor, TimeProvider? clock = null)
    {
        if (definition.Tools.Values.Any(tool => tool is MutationTool))
        {
            throw new ArgumentException("写入必须先持久化原请求。请使用 AgentKernel 和持久化存储。", nameof(definition));
        }

        runtime = new AgentRuntime(definition, actor, clock ?? TimeProvider.System);
    }

    /// <summary>每次调用使用独立的观察记录和预算。调用方取消时，未执行的提案不会继续调度。</summary>
    public Task<AgentRunResult> RunAsync(string goal, CancellationToken cancellationToken = default) =>
        RunCoreAsync(string.Empty, goal, null, cancellationToken);

    /// <summary>按请求号和内容标识加载原始资料。重复调用会重新执行，内存入口不按请求号去重。</summary>
    public Task<AgentRunResult> RunWithInputAsync(string requestId, string goal, AgentInputReference input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return RunCoreAsync(requestId, goal, input, cancellationToken);
    }

    // 每次调用都从空历史和独立预算开始。返回前再检查一次读权，避免泄露执行期间已被撤权的证据。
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
