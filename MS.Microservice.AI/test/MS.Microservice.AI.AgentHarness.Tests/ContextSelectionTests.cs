using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class ContextSelectionTests : IGoalVerifier
{
    private const string Original = "private-material";
    private static readonly AgentInputReference Reference = AgentInputReference.Create("file", "1", Original);
    private readonly TestAccess access = new();
    private readonly List<string> projections = [];
    private readonly RecordingGateway model = new(context => new SubmitAnswer("current",
        context.Feedback is null ? [2] : [6]));
    private int verifications;

    private AgentDefinition Definition(Func<AgentContext, IEnumerable<int>> select, int limit = 2048)
    {
        var query = new LookupTool("facts", id => id switch
        {
            "old" => new string('X', 80_000),
            "internal" => "private-data",
            _ => "current"
        });
        var tool = new QueryTool(new ToolContract("facts", "1", "查事实", _ => true, _ => true)
        {
            ModelValue = value =>
            {
                projections.Add(value);
                return value;
            }
        }, query);
        return new AgentDefinition("case", "1", new AgentLimits(10, 5, 2, 3, TimeSpan.FromSeconds(60)),
            access, this, [tool], model: model, requiredStep: context => context.Observations.Count switch
            {
                0 => new ReadTool("facts", "old"),
                1 => new ReadTool("facts", "internal"),
                2 => new ReadTool("facts", "current"),
                _ => null
            })
        {
            LoadInput = (_, _, _) => ValueTask.FromResult<string?>(Original),
            SelectEvidence = select,
            MaxContextCharacters = limit
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheCurrentPublicFactCanBeCitedEvenWhenOlderEvidenceExists(bool durable)
    {
        using var directory = new TestDirectory();
        var definition = Definition(context => context.Observations
            .Where(item => item.Request.Query == "current").Select(item => item.Number));
        if (durable)
        {
            var host = new AgentWorkflowHost(definition, Actor, directory.Open());
            var start = await host.StartWithInputAsync(Id, "check", Reference);
            var done = await host.RunAsync(Id, start.Version);
            Assert.Equal(AgentStopReason.Accepted, done.Reason);
            Assert.Equal(6, Assert.Single(done.Answer!.EvidenceSteps));
        }
        else
        {
            var done = await new ReadOnlyAgent(definition, Actor).RunWithInputAsync(Id, "check", Reference);
            Assert.Equal(AgentStopReason.Accepted, done.StopReason);
            Assert.Equal(6, Assert.Single(done.Answer!.EvidenceSteps));
        }

        Assert.Equal(1, verifications);
        Assert.Equal(["current", "current"], projections);
        Assert.Equal(2, model.Inputs.Count);
        Assert.All(model.Inputs, input =>
        {
            Assert.Null(input.Context.Input);
            Assert.Equal("check", input.Context.Goal);
            var read = Assert.Single(input.Context.Observations);
            Assert.Equal("current", read.Value);
            Assert.Equal(6, read.Number);
        });
    }

    [Theory]
    [InlineData(2, AgentStopReason.ContextTooLarge)]
    [InlineData(99, AgentStopReason.ContextUnavailable)]
    public async Task OversizedOrInventedEvidenceStopsBeforeAnySend(int step, AgentStopReason expected)
    {
        var definition = Definition(_ => [step]);
        var result = await new ReadOnlyAgent(definition, Actor).RunWithInputAsync(Id, "check", Reference);
        Assert.Equal(expected, result.StopReason);
        Assert.Empty(model.Inputs);
        Assert.Equal(0, result.Usage.Requests);
        Assert.Equal(0, result.Usage.UnreportedRequests);
        Assert.Equal(0, result.Usage.Cost);
        Assert.Equal(0, verifications);
    }

    [Fact]
    public async Task AnEvidenceSelectorCannotRestoreARevokedPermission()
    {
        using var directory = new TestDirectory();
        var selected = false;
        var definition = Definition(_ =>
        {
            selected = true;
            return [2];
        });
        var host = new AgentWorkflowHost(definition, Actor, directory.Open());
        var state = await host.StartWithInputAsync(Id, "check", Reference);
        for (var step = 0; step < 6; step++)
        {
            state = await host.StepAsync(Id, state.Version);
        }

        access.ToolsEnabled = false;
        var stopped = await host.RunAsync(Id, state.Version);
        Assert.Equal(AgentStopReason.AccessDenied, stopped.Reason);
        Assert.False(selected);
        Assert.Empty(model.Inputs);
        Assert.Empty(stopped.Steps);
    }

    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate)
    {
        verifications++;
        var complete = context.Observations.Count == 3 && context.Input?.Content == Original &&
            context.Observations[1].Value == "private-data" && candidate.EvidenceSteps.SequenceEqual([6]);
        return new GoalVerification(complete ? GoalVerdict.Accepted : GoalVerdict.Rejected);
    }
}
