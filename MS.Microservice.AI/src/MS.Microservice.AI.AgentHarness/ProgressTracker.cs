using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>只有事实或验收意见发生变化，才有理由再次执行相同的查询。</summary>
internal sealed class ProgressTracker
{
    private readonly Dictionary<ReadTool, string?> latest = [];
    private readonly HashSet<ReadTool> readsSinceChange = [];
    private readonly List<(SubmitAnswer Candidate, string? Feedback)> revisions = [];

    // 按历史顺序重建重复检测所需的记录。写入结果和目标变化都允许重新查询和修订答案。
    internal static ProgressTracker Restore(IEnumerable<AgentStep> steps)
    {
        var progress = new ProgressTracker();
        foreach (var step in steps)
        {
            switch (step)
            {
                case ToolObservation observation:
                    progress.RecordRead(observation.Request, observation.Value);
                    break;
                case WriteObservation:
                case TargetChangedStep:
                    progress.readsSinceChange.Clear();
                    progress.revisions.Clear();
                    break;
                case DecisionStep { Proposal: SubmitAnswer answer, Verification: { Verdict: GoalVerdict.Revise } check }:
                    progress.RecordRevision(answer, check.Feedback);
                    break;
            }
        }

        return progress;
    }

    // 事实或验收意见没有变化时，相同查询再次返回相同值就视为无进展，返回 false。
    public bool RecordRead(ReadTool request, string? value)
    {
        if (!latest.TryGetValue(request, out var previous) || previous != value)
        {
            latest[request] = value;
            readsSinceChange.Clear();
            revisions.Clear();
        }

        return readsSinceChange.Add(request);
    }

    // 同一答案、证据序列和修改意见再次出现时返回 false，防止在多份草稿间反复切换。
    public bool RecordRevision(SubmitAnswer candidate, string? feedback)
    {
        if (revisions.Any(prior => prior.Feedback == feedback &&
            prior.Candidate.Answer == candidate.Answer &&
            prior.Candidate.EvidenceSteps.AsSpan().SequenceEqual(candidate.EvidenceSteps.AsSpan())))
        {
            return false;
        }

        // 新的验收意见可能要求复查。相同意见只放行一次，防止查询和改答来回循环。
        if (!revisions.Any(prior => prior.Feedback == feedback))
        {
            readsSinceChange.Clear();
        }

        revisions.Add((candidate, feedback));
        return true;
    }
}
