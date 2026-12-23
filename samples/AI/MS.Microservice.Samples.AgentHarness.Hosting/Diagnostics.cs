using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.AgentHarness.Hosting;

public static class Diagnostics
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>只打印模拟业务的结论、凭据编号、调用轨迹和计数，不把整份私有快照写到控制台。</summary>
    public static string Describe(RunReplay replay, object? business = null, ApprovalPreview? preview = null) =>
        Describe(replay, business, preview, []);

    /// <summary>只允许输出领域预先声明的移交说明。模型可能在自由文本中复述私有资料。</summary>
    public static string Describe(RunReplay replay, object? business, ApprovalPreview? preview,
        IReadOnlyCollection<string> publicHelp)
    {
        var run = replay.Snapshot;
        return JsonSerializer.Serialize(new
        {
            run.RunId,
            run.Version,
            run.Status,
            run.Reason,
            run.Usage,
            Answer = run.Answer?.Answer,
            Evidence = run.Answer?.EvidenceSteps,
            Help = Handoff(run, publicHelp),
            Steps = run.Steps.Select(step => new { step.Number, Action = DescribeStep(step) }),
            Events = replay.Events.Select(entry => new { entry.Version, entry.Kind, entry.Step, entry.Tool }),
            Writes = run.Actions.Select(a => new
            {
                a.Request.Tool,
                a.Request.OperationId,
                a.Status,
                a.Attempts,
                a.Lookups,
                Choice = a.Approval?.Choice,
                ConsumedAt = a.Approval?.ConsumedAt
            }),
            Approval = preview is null ? null : new
            {
                preview.ApprovalId,
                preview.Request.Plan.Preview,
                preview.Request.Plan.TargetVersion,
                preview.RequestDigest,
                preview.ExpiresAt
            },
            Business = business
        }, Options);
    }

    private static string? Handoff(RunSnapshot run, IReadOnlyCollection<string> publicHelp)
    {
        if (run.Reason != AgentStopReason.HelpRequested)
        {
            return null;
        }

        var message = run.Steps.LastOrDefault() switch
        {
            DecisionStep { Proposal: RequestHelp request } => request.Reason,
            DecisionStep { Verification: { Verdict: GoalVerdict.NeedsHelp } check } => check.Feedback,
            _ => null
        };
        if (message is not null && publicHelp.Contains(message, StringComparer.Ordinal))
        {
            return message;
        }

        return "现有证据不足，请转交人工核实原始资料后再处理。";
    }

    private static string DescribeStep(AgentStep step) => step switch
    {
        DecisionStep { Proposal: ReadTool read } => "提议查询 " + read.ToolName,
        DecisionStep { Proposal: WriteTool write } => "申请写入 " + write.ToolName,
        DecisionStep { Proposal: RequestHelp } => "请求人工协助",
        DecisionStep decision => $"验收 {decision.Verification?.Verdict}",
        ToolObservation read => read.Value is null ? $"未查到 {read.Request.ToolName}" : $"查到 {read.Request.ToolName}",
        WriteObservation write => $"确认写入 {write.Tool}",
        TargetChangedStep => "目标已变化，原审批失效",
        ReadTimeoutStep => "查询超时",
        ModelAttemptStep attempt => $"模型尝试 {attempt.Failure}",
        _ => "未识别的步骤"
    };
}
