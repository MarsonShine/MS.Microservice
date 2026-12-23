using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>保留循环进度和决策重试所需的格式、反馈及尝试次数。每次尝试都要重新预留请求额度。</summary>
internal sealed record LoopState(
    string Goal,
    DateTimeOffset Deadline,
    ImmutableList<AgentStep> Steps,
    AgentUsage Usage,
    AgentStopReason? StopReason = null,
    int Attempts = 0,
    ModelFormat Format = ModelFormat.Schema,
    string? Feedback = null,
    AgentProposal? Required = null)
{
    // 最后一步若是查询提案或可重试的超时记录，下一步仍执行原查询。
    internal ReadTool? PendingRead => Steps.LastOrDefault() switch
    {
        DecisionStep { Proposal: ReadTool read } => read,
        ReadTimeoutStep failed => failed.Request,
        _ => null
    };

    // 写入提案在收到结果前仍是最后一步。若已冻结为写入动作，内核优先处理该动作。
    internal WriteTool? PendingWrite => Steps.LastOrDefault() is DecisionStep { Proposal: WriteTool write } ? write : null;

    internal LoopState Stop(AgentStopReason reason) => this with { StopReason = reason };

    // 追加一步就结束当前决策，清除必做提案和本轮尝试次数。累计用量仍计入整次运行。
    internal LoopState Append(AgentStep step, AgentStopReason? stop = null, string? feedback = null) =>
        this with
        {
            Steps = Steps.Add(step),
            StopReason = stop,
            Feedback = feedback,
            Required = null,
            Attempts = 0
        };
}
