using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

/// <summary>决策时可见的只读快照。后续查询不会改变已经交给决策源的快照。</summary>
public sealed record AgentContext(
    string Goal,
    ImmutableArray<string> AvailableTools,
    ImmutableList<ToolObservation> Observations,
    string? Feedback)
{
    /// <summary>向受信的领域代码提供原始资料。发送给模型的上下文不保留该字段。</summary>
    [JsonIgnore]
    public AgentInput? Input
    {
        get; init;
    }

    public ImmutableList<WriteObservation> Writes { get; init; } = [];
}

/// <summary>决策源只提出下一步建议。是否读取工具、是否接受答案，由内核根据提案和验收结果决定。</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ReadTool), "read")]
[JsonDerivedType(typeof(WriteTool), "write")]
[JsonDerivedType(typeof(SubmitAnswer), "answer")]
[JsonDerivedType(typeof(RequestHelp), "help")]
public abstract record AgentProposal;

public sealed record ReadTool(string ToolName, string Query) : AgentProposal;

/// <summary>提交候选答案，并引用本次可见的非空查询结果或已确认的写入回执。步号沿用原记录，筛选证据后也不能重新编号。</summary>
public sealed record SubmitAnswer(string Answer, ImmutableArray<int> EvidenceSteps) : AgentProposal;

public sealed record RequestHelp(string Reason) : AgentProposal;

public interface IDecisionSource
{
    /// <summary>根据原始资料和已验证的事实提出下一步。可信脚本也必须通过提案申请工具调用，不能自行外调。</summary>
    ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken);
}

/// <summary>由宿主提供的只读查询。实现不得修改业务数据。</summary>
public interface IReadOnlyTool
{
    string Name
    {
        get;
    }

    /// <summary>查询指定内容。查无记录时返回 <see langword="null"/>，让决策源决定是否补查。</summary>
    ValueTask<string?> ReadAsync(string query, CancellationToken cancellationToken);
}

/// <summary>依据目标和已有观察独立验收答案。需要补查时返回修改意见，由循环统一调度工具。</summary>
public interface IGoalVerifier
{
    /// <summary>用原始资料核实候选答案。引用存在只说明取到了证据，仍需检查归属、版本和业务约束。</summary>
    /// <remarks>可修正时返回 Revise，证据不足且需人工介入时返回 NeedsHelp，确定无法完成时返回 Rejected。</remarks>
    GoalVerification Verify(AgentContext context, SubmitAnswer candidate);
}

public enum GoalVerdict
{
    Accepted = 1,
    Revise,
    Rejected,
    NeedsHelp
}

/// <summary>返回 Revise 时，反馈应说明还缺哪项证据，供下一轮决策使用。</summary>
public sealed record GoalVerification(GoalVerdict Verdict, string? Feedback = null);
