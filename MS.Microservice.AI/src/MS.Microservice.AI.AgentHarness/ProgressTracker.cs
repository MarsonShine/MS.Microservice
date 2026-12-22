using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>只有事实或验收意见发生变化，才有理由再次执行相同的查询。</summary>
internal sealed class ProgressTracker
{
    private readonly Dictionary<ReadTool, string?> latest = [];
    private readonly HashSet<ReadTool> readsSinceChange = [];
    private readonly List<(SubmitAnswer Candidate, string? Feedback)> revisions = [];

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

    public bool RecordRevision(SubmitAnswer candidate, string? feedback)
    {
        // 答案相同也可能换了证据。按步号逐个比较，避免把重新构造的同一组引用当成进展。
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
