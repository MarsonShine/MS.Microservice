using MS.Microservice.AI.AgentHarness;
using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;

namespace MS.Microservice.Samples.AgentHarness.Tests;

/// <summary>各领域只提供真实查询和预期事实。用无效引用触发纠正，再请求人工处理，整个过程不能产生写入。</summary>
internal sealed class ReadOnlyContract(ReadTool query) : IModelGateway
{
    private readonly List<ModelInput> inputs = [];

    public string Route => "offline/contract";
    public decimal? MaxRequestCost => null;

    public ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
    {
        inputs.Add(input);
        AgentProposal proposal = inputs.Count switch
        {
            1 => query,
            2 => new SubmitAnswer("尚未核实", [99]),
            _ => new RequestHelp("请人工核实适用证据。")
        };
        return ValueTask.FromResult(new ModelReply(proposal));
    }

    internal async Task VerifyAsync(AgentWorkflowHost host, string requestId, RunSnapshot start, string expectedFact)
    {
        var proposed = await host.StepAsync(requestId, start.Version);
        Assert.Single(inputs);
        Assert.Equal(0, proposed.Usage.ToolCalls);
        var read = await host.StepAsync(requestId, proposed.Version);
        Assert.Single(inputs);
        Assert.Equal(1, read.Usage.ToolCalls);
        var observed = Assert.Single(read.Steps.OfType<ToolObservation>());
        Assert.Equal(query, observed.Request);
        Assert.Contains(expectedFact, observed.Value);
        var result = await host.RunAsync(requestId, read.Version);
        Assert.Equal(AgentStopReason.HelpRequested, result.Reason);
        Assert.Null(result.Answer);
        Assert.Empty(result.Actions);
        Assert.Equal(1, result.Usage.ToolCalls);
        Assert.Equal(3, result.Usage.Requests);
        Assert.Equal(3, inputs.Count);
        var shown = Assert.Single(inputs[1].Context.Observations);
        Assert.Equal(observed.Number, shown.Number);
        Assert.Contains(expectedFact, shown.Value);
        Assert.NotNull(inputs[2].Context.Feedback);
        var revision = Assert.IsType<DecisionStep>(result.Steps[2]);
        Assert.Equal(GoalVerdict.Revise, revision.Verification?.Verdict);

        var replay = await host.ReplayAsync(requestId);
        Assert.Equal(result.Version, replay.Snapshot.Version);
        Assert.All(replay.Events, entry => Assert.Equal(start.RunId, entry.RunId));
        Assert.DoesNotContain(replay.Events, entry => entry.OperationId.HasValue);
        Assert.Equal(3, inputs.Count);
    }
}
