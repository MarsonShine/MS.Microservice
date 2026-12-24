using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class StructuredToolTests
{
    private const string First = """{"Quantity":2,"Item":"A"}""";
    private const string Canonical = """{"Item":"A","Quantity":2}""";
    private sealed record Selection(string Item, int Quantity);

    private static ToolContract Register(string name) => ToolContract.ForJson<Selection>(name, "2", "只接受 A 项的 1 至 5 件",
        item => item.Item == "A" && item.Quantity is > 0 and <= 5, _ => true);

    [Theory]
    [InlineData("""{"Quantity":2}""")]
    [InlineData("""{"Item":"A"}""")]
    [InlineData("""{"Item":"A","Item":"A","Quantity":2}""")]
    [InlineData("""{"Item":"A","Quantity":"2"}""")]
    [InlineData("""{"Item":"A","Quantity":2,"Approver":"private"}""")]
    [InlineData("""{"Item":"A","Quantity":2,"Unknown":"private"}""")]
    [InlineData("""{"Item":"A","Quantity":6}""")]
    [InlineData("""{"Item":null,"Quantity":2}""")]
    [InlineData("null")]
    [InlineData("[]")]
    public async Task AnInvalidDtoReachesNeitherReadNorWriteHandlers(string argument)
    {
        using var scenario = new WriteScenario();
        scenario.Decide = _ => new WriteTool("save", argument);
        var host = scenario.Open(new SafeWriteTool(Register("save"), scenario, scenario.Policy));
        var start = await host.StartAsync(Id, "goal", "1");
        var stopped = await host.RunAsync(Id, start.Version);
        Assert.Equal(AgentStopReason.InvalidProposal, stopped.Reason);
        Assert.Empty(scenario.Sends);
        Assert.Empty(stopped.Actions);
        var decision = Assert.IsType<DecisionStep>(Assert.Single(stopped.Steps));
        Assert.Contains("允许字段", decision.ValidationMessage);
        Assert.Equal(string.Empty, Assert.IsType<WriteTool>(decision.Proposal).Argument);
        var tool = new LookupTool("get", _ => "12");
        var read = new AgentDefinition("stock", "2", scenario.Limits, scenario.Access, scenario,
            [new QueryTool(Register("get"), tool)], new ScriptedModel(_ => new ReadTool("get", argument)));
        var result = await new ReadOnlyAgent(read, Actor).RunAsync("goal");
        Assert.Equal(AgentStopReason.InvalidProposal, result.StopReason);
        Assert.Empty(tool.Queries);
    }

    [Fact]
    public async Task SchemaAndHandlerUseTheSameRequiredPropertiesAndCanonicalValues()
    {
        var tool = new LookupTool("get", _ => "12");
        var contract = Register("get") with
        {
            ModelValue = value => value
        };
        var model = new RecordingGateway(context => context.Observations.IsEmpty
            ? new ReadTool("get", First) : new SubmitAnswer("12", [2]));
        var definition = new AgentDefinition("stock", "2", new AgentLimits(6, 3, 2, 2, TimeSpan.FromSeconds(30)),
            new TestAccess(), new StockVerifier(), [new QueryTool(contract, tool)], model: model);
        var result = await new ReadOnlyAgent(definition, Actor).RunAsync(Canonical);
        Assert.Equal(AgentStopReason.Accepted, result.StopReason);
        Assert.Equal(Canonical, Assert.Single(tool.Queries));
        var description = Assert.Single(model.Inputs[0].Tools);
        var schema = description.ArgumentSchema!.Value;
        Assert.True(schema.GetProperty("properties").TryGetProperty("Item", out _));
        Assert.Equal("integer", schema.GetProperty("properties").GetProperty("Quantity").GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["Item", "Quantity"], schema.GetProperty("required").EnumerateArray().Select(p => p.GetString()));
    }

    [Fact]
    public async Task ReorderingPropertiesCannotChangeAnIntentOrCreateAnotherWrite()
    {
        using var scenario = new WriteScenario();
        scenario.Decide = context => new WriteTool("save", context.Writes.IsEmpty ? First : Canonical);
        var host = scenario.Open(new SafeWriteTool(Register("save"), scenario, scenario.Policy));
        var start = await host.StartAsync(Id, "goal", "1");
        var result = await host.RunAsync(Id, start.Version);
        Assert.Equal(AgentStopReason.NoProgress, result.Reason);
        var frozen = Assert.Single(scenario.Sends);
        Assert.Equal(Canonical, frozen.Argument);
        Assert.Equal(Canonical, frozen.Plan.Payload);
        Assert.Equal(frozen, Assert.Single(result.Actions).Request);
        Assert.Single(scenario.Records);
    }
}

internal sealed class RecordingGateway(Func<AgentContext, AgentProposal> decide) : IModelGateway
{
    public string Route => "offline";
    public decimal? MaxRequestCost => 1m;
    internal List<ModelInput> Inputs { get; } = [];

    public ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
    {
        Inputs.Add(input);
        return ValueTask.FromResult(new ModelReply(decide(input.Context), Tokens: 1, Cost: .1m));
    }
}
