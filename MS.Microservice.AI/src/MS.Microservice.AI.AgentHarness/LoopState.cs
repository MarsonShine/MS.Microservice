using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>保存任务进度和当前决策的重试信息，让重启后的下一次尝试沿用上次的格式和修改意见。</summary>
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
    // 恢复时若最后一步只是提出查询，或上一次查询超时，就接着查同一项，无需再问模型。
    internal ReadTool? PendingRead => Steps.LastOrDefault() switch
    {
        DecisionStep { Proposal: ReadTool read } => read,
        ReadTimeoutStep failed => failed.Request,
        _ => null
    };

    // 仅看最后一步，分不清写入还没准备好，还是正在等回执。内核要先检查是否已有对应的写入请求。
    internal WriteTool? PendingWrite => Steps.LastOrDefault() is DecisionStep { Proposal: WriteTool write } ? write : null;

    internal LoopState Stop(AgentStopReason reason) => this with { StopReason = reason };

    // 本轮决策到此结束。下一轮从第一次尝试算起，整个任务用过的额度不变。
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
