using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>同一逻辑决策的重试沿用原上下文，但每次都先扣减一次请求额度。</summary>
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
    internal ReadTool? PendingRead => Steps.LastOrDefault() switch
    {
        DecisionStep { Proposal: ReadTool read } => read,
        ReadTimeoutStep failed => failed.Request,
        _ => null
    };
    internal WriteTool? PendingWrite => Steps.LastOrDefault() is DecisionStep { Proposal: WriteTool write } ? write : null;

    internal LoopState Stop(AgentStopReason reason) => this with { StopReason = reason };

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
