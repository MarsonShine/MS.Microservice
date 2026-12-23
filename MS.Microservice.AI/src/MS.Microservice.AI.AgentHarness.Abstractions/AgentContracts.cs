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
    /// <summary>供脚本和验收器核对原始资料。发给模型的数据中不包含这份原文。</summary>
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

/// <summary>提交候选答案，并用原始步号注明依据。</summary>
/// <remarks>只能引用本轮看得到的非空查询结果或已确认的写入回执。例如，只保留第 2、5 步时，仍须引用 2 和 5。</remarks>
public sealed record SubmitAnswer(string Answer, ImmutableArray<int> EvidenceSteps) : AgentProposal;

public sealed record RequestHelp(string Reason) : AgentProposal;

public interface IDecisionSource
{
    /// <summary>根据已有资料和查询结果建议下一步做什么。</summary>
    /// <remarks>需要调用工具时，请返回相应的提案，由内核检查权限和预算。脚本不能自行调用外部服务。</remarks>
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

/// <summary>根据任务目标和已有证据判断能否接受答案。需要补查时，返回修改意见，由内核安排查询。</summary>
public interface IGoalVerifier
{
    /// <summary>对照原始资料，判断证据能否支持候选答案。</summary>
    /// <remarks>内核只检查引用是否有效。验收器还要核对资料的归属和版本，并检查业务条件，例如购买凭证是否属于当前用户。
    /// 能改正时返回 Revise，需要人工核实时返回 NeedsHelp，确定无法完成时返回 Rejected。</remarks>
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
