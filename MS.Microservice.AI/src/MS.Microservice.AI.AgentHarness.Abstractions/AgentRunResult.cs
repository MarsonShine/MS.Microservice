using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

public enum AgentStopReason
{
    Accepted = 1,
    Rejected,
    HelpRequested,
    InvalidProposal,
    NoProgress,
    StepLimitReached,
    AccessDenied,
    InvalidToolResult,
    RequestLimitReached,
    DecisionLimitReached,
    ToolLimitReached,
    CostLimitReached,
    DeadlineReached,
    ModelFailed,
    Cancelled,
    WriteRejected,
    IntentConflict,
    IdempotencyExpired
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(DecisionStep), "decision")]
[JsonDerivedType(typeof(ToolObservation), "observation")]
[JsonDerivedType(typeof(WriteObservation), "write")]
[JsonDerivedType(typeof(ModelAttemptStep), "attempt")]
public abstract record AgentStep(int Number);

public sealed record DecisionStep(int Number, AgentProposal Proposal, GoalVerification? Verification = null)
    : AgentStep(Number);

public sealed record ToolObservation(int Number, ReadTool Request, string? Value) : AgentStep(Number);

/// <summary>保留本次运行的步骤。未通过验收的候选答案只出现在轨迹里，调用方从 Answer 只能拿到已验收的答案。</summary>
public sealed record AgentRunResult(AgentStopReason StopReason, ImmutableArray<AgentStep> Steps)
{
    public AgentUsage Usage { get; init; } = new();

    public SubmitAnswer? Answer => StopReason == AgentStopReason.Accepted
        && Steps is [.., DecisionStep { Proposal: SubmitAnswer answer, Verification.Verdict: GoalVerdict.Accepted }]
            ? answer
            : null;
}
