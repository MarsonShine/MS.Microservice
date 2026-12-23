using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class DecisionContractTests
{
    [Theory]
    [InlineData(1, AgentStopReason.ToolLimitReached)]
    [InlineData(2, AgentStopReason.Accepted)]
    public async Task RequiredReadAndEachRetryStayInsideTheOriginalBudget(int calls, AgentStopReason expected)
    {
        using var directory = new TestDirectory();
        var responses = 0;
        var handler = new LookupTool("get", _ => responses++ == 0 ? throw new TimeoutException() : "12");
        var gateway = new AnswerGateway();
        var query = new QueryTool(new ToolContract("get", "v3", "读库存", x => x == "item", x => x == "12")
        {
            ModelValue = value => value
        },
            handler, TimeSpan.FromSeconds(5));
        var limits = new AgentLimits(8, 2, 1, calls, TimeSpan.FromSeconds(30));
        var definition = new AgentDefinition("stock", "1", limits, new TestAccess(), new StockVerifier(),
            [query], model: gateway, requiredStep: context =>
                context.Observations.Count == 0 ? new ReadTool("get", context.Goal) : null);
        AgentKernel Open() => new(definition, Actor, directory.Open());
        var start = await Open().StartAsync(Id, "item", "1");
        var proposed = await Open().StepAsync(Id, start.Version);
        Assert.Equal(0, proposed.Usage.Requests);
        var timeout = await Open().StepAsync(Id, proposed.Version);
        Assert.IsType<ReadTimeoutStep>(timeout.Steps[^1]);
        Assert.Equal(1, timeout.Usage.ToolCalls);
        Assert.Empty(timeout.Steps.OfType<ToolObservation>());
        var final = await Open().RunAsync(Id, timeout.Version);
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
    public async Task DeterministicRequestsCannotBypassAuthorization()
    {
        using var scenario = new WriteScenario();
        using var directory = new TestDirectory();
        scenario.Access.ToolsEnabled = false;
        var gateway = new AnswerGateway();
        var definition = new AgentDefinition("stock", "1", scenario.Limits, scenario.Access, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)], model: gateway,
            requiredStep: _ => new WriteTool("save", "A"));
        var kernel = new AgentKernel(definition, Actor, directory.Open());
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
        var loop = new AgentLoop(model, [new LookupTool("get", _ => "conflicting")], new Escalate(), 3);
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
