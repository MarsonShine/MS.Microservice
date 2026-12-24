using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class DecisionContractTests
{
    [Fact]
    public async Task ConcurrentQueriesKeepTheirEvidenceAndBudgetSeparate()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new ReadOnlyAgent(new DelayedDecision(entered, release),
            [new LookupTool("get", _ => "11")], new StockVerifier(), 3);
        var second = new ReadOnlyAgent(new ScriptedModel(context => context.Observations.IsEmpty
            ? new ReadTool("get", context.Goal)
            : new SubmitAnswer(context.Observations[0].Value!, [2])),
            [new LookupTool("get", _ => "22")], new StockVerifier(), 3);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = first.RunAsync("A", timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        var other = await second.RunAsync("B", timeout.Token);
        release.SetResult();
        var result = await pending;

        Assert.Equal("11", result.Answer?.Answer);
        Assert.Equal("22", other.Answer?.Answer);
        Assert.Equal(1, result.Usage.ToolCalls);
        Assert.Equal(2, result.Usage.Decisions);
        Assert.Equal(result.Usage, other.Usage);
    }

    private sealed class DelayedDecision(TaskCompletionSource entered, TaskCompletionSource release) : IDecisionSource
    {
        public async ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken)
        {
            if (context.Observations.IsEmpty)
            {
                return new ReadTool("get", context.Goal);
            }

            entered.SetResult();
            await release.Task.WaitAsync(cancellationToken);
            return new SubmitAnswer(context.Observations[0].Value!, [2]);
        }
    }

    [Theory]
    [InlineData(1, AgentStopReason.ToolLimitReached)]
    [InlineData(2, AgentStopReason.Accepted)]
    public async Task RequiredReadAndEachRetryStayInsideTheOriginalBudget(int calls, AgentStopReason expected)
    {
        using var directory = new TestDirectory();
        var (definition, handler, gateway) = StockCheck(calls);
        AgentWorkflowHost Open() => new(definition, Actor, directory.Open());
        var start = await Open().StartAsync(Id, "item", "1");
        var proposed = await Open().StepAsync(Id, start.Version);
        Assert.Equal(0, proposed.Usage.Requests);
        var timeout = await Open().StepAsync(Id, proposed.Version);
        Assert.IsType<ReadTimeoutStep>(timeout.Steps[^1]);
        Assert.Equal(1, timeout.Usage.ToolCalls);
        Assert.Empty(timeout.Steps.OfType<ToolObservation>());
        var final = await Open().RunAsync(Id, timeout.Version);
        var memory = StockCheck(calls);
        var result = await new ReadOnlyAgent(memory.Definition, Actor).RunAsync("item");
        AssertSameResult(result, final);
        Assert.Equal(handler.Queries, memory.Handler.Queries);
        Assert.Equal(gateway.Calls, memory.Gateway.Calls);
        Assert.Equal(expected, final.Reason);
        Assert.Equal(calls, handler.Queries.Count);
        Assert.Equal(calls, final.Usage.ToolCalls);
        Assert.Equal(calls - 1, gateway.Calls);
        Assert.Equal(gateway.Calls, final.Usage.Requests);
        if (calls == 2)
        {
            Assert.Equal("v3", Assert.Single(final.Steps.OfType<ToolObservation>()).ToolVersion);
            Assert.Equal(3, Assert.Single(final.Answer!.EvidenceSteps));
        }
    }

    [Fact]
    public async Task RevokingReadAccessHidesTheSameEvidenceAtBothEntries()
    {
        using var directory = new TestDirectory();
        var memory = StockCheck(2, revoke: true);
        var result = await new ReadOnlyAgent(memory.Definition, Actor).RunAsync("item");
        var durable = StockCheck(2, revoke: true);
        var host = new AgentWorkflowHost(durable.Definition, Actor, directory.Open());
        var start = await host.StartAsync(Id, "item", "1");
        var stopped = await host.RunAsync(Id, start.Version);
        AssertSameResult(result, stopped);
        Assert.Equal(AgentStopReason.AccessDenied, stopped.Reason);
        Assert.Empty(stopped.Steps);
        Assert.Equal(0, durable.Gateway.Calls);
        Assert.Equal(0, memory.Gateway.Calls);
    }

    private static void AssertSameResult(AgentRunResult result, RunSnapshot snapshot)
    {
        Assert.Equal(result.StopReason, snapshot.Reason);
        Assert.Equal(result.Usage, snapshot.Usage);
        Assert.Equal(result.Answer?.Answer, snapshot.Answer?.Answer);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(result.Steps),
            System.Text.Json.JsonSerializer.Serialize(snapshot.Steps));
    }

    private static (AgentDefinition Definition, LookupTool Handler, AnswerGateway Gateway) StockCheck(
        int calls, bool revoke = false)
    {
        var access = new TestAccess();
        var responses = 0;
        var handler = new LookupTool("get", _ =>
        {
            if (responses++ == 0)
            {
                throw new TimeoutException();
            }

            access.ToolsEnabled = !revoke;
            return "12";
        });
        var gateway = new AnswerGateway();
        var contract = new ToolContract("get", "v3", "读库存", x => x == "item", x => x == "12")
        {
            ModelValue = value => value
        };
        var query = new QueryTool(contract, handler, TimeSpan.FromSeconds(5));
        var limits = new AgentLimits(8, 2, 1, calls, TimeSpan.FromSeconds(30));
        var definition = new AgentDefinition("stock", "1", limits, access, new StockVerifier(), [query], model: gateway,
            requiredStep: context => context.Observations.Count == 0 ? new ReadTool("get", context.Goal) : null);
        return (definition, handler, gateway);
    }

    [Fact]
    public async Task DeterministicRequestsCannotBypassAuthorization()
    {
        using var scenario = new WriteScenario();
        using var directory = new TestDirectory();
        scenario.Access.ToolsEnabled = false;
        var gateway = new AnswerGateway();
        var definition = new AgentDefinition("stock", "1", scenario.Limits, scenario.Access, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)], model: gateway,
            requiredStep: _ => new WriteTool("save", "A"));
        var kernel = new AgentWorkflowHost(definition, Actor, directory.Open());
        var start = await kernel.StartAsync(Id, "save", "1");
        var stopped = await kernel.RunAsync(Id, start.Version);
        Assert.Equal(AgentStopReason.AccessDenied, stopped.Reason);
        Assert.Empty(scenario.Sends);
        Assert.Equal(0, gateway.Calls);
    }

    [Fact]
    public async Task IndependentVerifierCanEscalateAnAmbiguousResult()
    {
        var model = new ScriptedModel(c => c.Observations.Count == 0
            ? new ReadTool("get", "item") : new SubmitAnswer("yes", [2]));
        var loop = new ReadOnlyAgent(model, [new LookupTool("get", _ => "conflicting")], new Escalate(), 3);
        var result = await loop.RunAsync("item");
        Assert.Equal(AgentStopReason.HelpRequested, result.StopReason);
        Assert.Null(result.Answer);
        Assert.Equal("请人工核对冲突记录。", Assert.IsType<DecisionStep>(result.Steps[^1]).Verification?.Feedback);
    }

    private sealed class Escalate : IGoalVerifier
    {
        public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
            new(GoalVerdict.NeedsHelp, "请人工核对冲突记录。");
    }

    private sealed class AnswerGateway : IModelGateway
    {
        public string Route => "test";
        public decimal? MaxRequestCost => null;
        internal int Calls
        {
            get; private set;
        }
        public ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(new ModelReply(new SubmitAnswer("12", [input.Context.Observations[^1].Number])));
        }
    }
}
