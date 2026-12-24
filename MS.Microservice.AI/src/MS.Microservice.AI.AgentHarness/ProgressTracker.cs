using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>只有事实或验收意见发生变化，才有理由再次执行相同的查询。</summary>
internal sealed class ProgressTracker
{
    private readonly Dictionary<ReadTool, string?> latest = [];
    private readonly HashSet<ReadTool> readsSinceChange = [];
    private readonly List<(SubmitAnswer Candidate, string? Feedback)> revisions = [];

    // 重启后也要能识别重复查询。按原顺序读回步骤，遇到写入成功或目标变化时，允许重新查询和修改答案。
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

    // 同一项查询又得到了相同的结果，且期间没有新事实或新的修改意见，就返回 false。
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

    // 同一份答案换了证据，仍值得再验一次。只有答案、引用的步号和修改意见都重复时才返回 false。
    public bool RecordRevision(SubmitAnswer candidate, string? feedback)
    {
        if (revisions.Any(prior => prior.Feedback == feedback &&
            prior.Candidate.Answer == candidate.Answer &&
            prior.Candidate.EvidenceSteps.AsSpan().SequenceEqual(candidate.EvidenceSteps.AsSpan())))
        {
            return false;
        }

        // 第一次收到新的修改意见时允许复查，避免同一条意见反复触发相同的查询。
        if (!revisions.Any(prior => prior.Feedback == feedback))
        {
            readsSinceChange.Clear();
        }

        revisions.Add((candidate, feedback));
        return true;
    }
}
