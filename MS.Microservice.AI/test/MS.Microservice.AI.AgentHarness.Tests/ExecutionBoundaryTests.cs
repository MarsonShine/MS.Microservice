using System.Text.Json;
using System.Transactions;
using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class ExecutionBoundaryTests
{
    [Fact]
    public async Task AmbientTransactionsAreRejectedBeforeAnyDecisionOrReservation()
    {
        using var directory = new TestDirectory();
        var script = new ScriptedModel(_ => new RequestHelp("请核对编号。"));
        var definition = new AgentDefinition("stock", "1", new AgentLimits(2, 1, 0, 0, TimeSpan.FromMinutes(1)),
            new TestAccess(), new StockVerifier(), [], script);
        var host = new AgentWorkflowHost(definition, Actor, directory.Open());
        var start = await host.StartAsync(Id, "item", "1");
        using var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReadOnlyAgent(definition, Actor).RunAsync("item"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync("other", "item", "1"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StepAsync(Id, start.Version));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CancelAsync(Id, start.Version));
        Assert.Equal(start.Version, (await host.GetAsync(Id)).Version);
        Assert.Empty(script.Calls);
    }

    [Theory]
    [InlineData("read", AgentStopReason.ToolFailed, 1)]
    [InlineData("input", AgentStopReason.InvalidProposal, 0)]
    [InlineData("output", AgentStopReason.InvalidToolResult, 1)]
    [InlineData("verify", AgentStopReason.VerifierFailed, 1)]
    [InlineData("script", AgentStopReason.ModelFailed, 0)]
    public async Task ExtensionFailuresEndTheClaimWithoutPublishingDiagnosticData(string fault, AgentStopReason reason, int calls)
    {
        using var directory = new TestDirectory();
        var tool = new LookupTool("get", _ => fault == "read" ? throw new IOException("private") : "12");
        var contract = new ToolContract("get", "1", "查库存",
            _ => fault != "input" || JsonSerializer.Deserialize<bool>("private"),
            _ => fault != "output" || JsonSerializer.Deserialize<bool>("private"));
        var script = new ScriptedModel(context => fault == "script" ? throw new InvalidOperationException("private")
            : context.Observations.Count == 0 ? new ReadTool("get", "item") : new SubmitAnswer("12", [2]));
        var definition = new AgentDefinition("stock", "1", new AgentLimits(6, 3, 0, 2, TimeSpan.FromMinutes(1)),
            new TestAccess(), new BrokenVerifier(), [new QueryTool(contract, tool)], script);
        var host = new AgentWorkflowHost(definition, Actor, directory.Open());
        var start = await host.StartAsync(Id, "item", "1");
        var stopped = await host.RunAsync(Id, start.Version);
        Assert.Equal(reason, stopped.Reason);
        Assert.Equal(RunStatus.Failed, stopped.Status);
        Assert.Null(stopped.ExecutionId);
        Assert.Null(stopped.Answer);
        Assert.Equal(calls, stopped.Usage.ToolCalls);
        Assert.Equal(calls, tool.Queries.Count);
        Assert.Equal(fault == "verify" ? 1 : 0, stopped.Steps.OfType<ToolObservation>().Count());
        Assert.DoesNotContain("private", JsonSerializer.Serialize(await host.ReplayAsync(Id)));
    }

    [Fact]
    public async Task RevocationDuringTheLastDecisionPreventsAcceptanceOfAWrite()
    {
        using var scenario = new WriteScenario();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var directory = new TestDirectory();
        var definition = new AgentDefinition("write", "1", scenario.Limits, scenario.Access, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)], new WaitingScript(entered, resume));
        var host = new AgentWorkflowHost(definition, Actor, directory.Open());
        var start = await host.StartAsync(Id, "save", "1");
        var running = host.RunAsync(Id, start.Version);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scenario.Access.ToolsEnabled = false;
        resume.SetResult();
        var result = await running;
        Assert.Equal(AgentStopReason.AccessDenied, result.Reason);
        Assert.Null(result.Answer);
        Assert.Empty(result.Actions);
        Assert.Empty(result.Steps);
        Assert.Single(scenario.Records);
        Assert.Single(scenario.Sends);
    }

    private sealed class WaitingScript(TaskCompletionSource entered, TaskCompletionSource resume) : IDecisionSource
    {
        public async ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken)
        {
            if (context.Writes.IsEmpty)
            {
                return new WriteTool("save", "A");
            }

            entered.SetResult();
            await resume.Task.WaitAsync(cancellationToken);
            return new SubmitAnswer(context.Writes[0].Value, [context.Writes[0].Number]);
        }
    }

    private sealed class BrokenVerifier : IGoalVerifier
    {
        public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
            throw new InvalidOperationException("private");
    }
}
