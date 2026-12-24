using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness.Tests;

internal sealed class ScriptedModel(Func<AgentContext, AgentProposal> decide) : IDecisionSource
{
    public List<AgentContext> Calls
    {
        get;
    } = [];

    public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken)
    {
        Calls.Add(context);
        return ValueTask.FromResult(decide(context));
    }
}

internal sealed class LookupTool(string name, Func<string, string?> lookup) : IReadOnlyTool
{
    public string Name
    {
        get;
    } = name;

    public List<string> Queries
    {
        get;
    } = [];

    public ValueTask<string?> ReadAsync(string query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return ValueTask.FromResult(lookup(query));
    }
}

/// <summary>这个场景以零件编号为查询目标。即使引用了真实记录，其他零件或较早的库存也不能证明当前库存。</summary>
internal sealed class StockVerifier : IGoalVerifier
{
    public int Calls
    {
        get;
        private set;
    }

    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate)
    {
        Calls++;
        var latest = context.Observations.LastOrDefault(read => read.Request.Query == context.Goal);
        if (latest is null || !candidate.EvidenceSteps.Contains(latest.Number) || latest.Value != candidate.Answer)
        {
            return new GoalVerification(GoalVerdict.Revise, "请核对该零件最近一次查到的库存。");
        }

        return new GoalVerification(GoalVerdict.Accepted);
    }
}

internal sealed class RejectingVerifier : IGoalVerifier
{
    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
        new(GoalVerdict.Rejected, "当前记录不适用于本次查询。");
}
