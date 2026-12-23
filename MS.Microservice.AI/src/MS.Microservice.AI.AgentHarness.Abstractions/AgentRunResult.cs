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
    IdempotencyExpired,
    ApprovalDeclined,
    ApprovalExpired,
    ApprovalMismatch,
    TargetBlocked,
    ToolFailed,
    VerifierFailed,
    ContextUnavailable,
    ContextTooLarge,

    /// <summary>授权服务未能给出可靠结论。内核停止普通调度，不将服务故障记为拒绝授权。</summary>
    AuthorizationFailed,

    /// <summary>用量回执矛盾、计价超出声明上界或费用无法表示。停止后续请求，交由宿主核账。</summary>
    ModelUsageInvalid
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(DecisionStep), "decision")]
[JsonDerivedType(typeof(ToolObservation), "observation")]
[JsonDerivedType(typeof(WriteObservation), "write")]
[JsonDerivedType(typeof(TargetChangedStep), "targetChanged")]
[JsonDerivedType(typeof(ReadTimeoutStep), "readTimeout")]
[JsonDerivedType(typeof(ModelAttemptStep), "attempt")]
public abstract record AgentStep(int Number);

public sealed record DecisionStep(int Number, AgentProposal Proposal, GoalVerification? Verification = null)
    : AgentStep(Number)
{
    /// <summary>参数无效时只提示可修正的范围，不转发输入内容或解析异常。</summary>
    public string? ValidationMessage
    {
        get; init;
    }
}

public sealed record ToolObservation(int Number, ReadTool Request, string? Value, string ToolVersion = "1") : AgentStep(Number);

/// <summary>超时只记录尝试，不产生证据。重试前仍要检查当前权限和剩余预算。</summary>
public sealed record ReadTimeoutStep(int Number, ReadTool Request, string ToolVersion) : AgentStep(Number);

/// <summary>保留本次运行的步骤。未通过验收的候选答案只出现在轨迹里，调用方从 Answer 只能拿到已验收的答案。</summary>
public sealed record AgentRunResult(AgentStopReason StopReason, ImmutableArray<AgentStep> Steps)
{
    public AgentUsage Usage { get; init; } = new();

    public SubmitAnswer? Answer => StopReason == AgentStopReason.Accepted
        && Steps is [.., DecisionStep { Proposal: SubmitAnswer answer, Verification.Verdict: GoalVerdict.Accepted }]
            ? answer
            : null;
}
