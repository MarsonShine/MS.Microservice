using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class VersionedInputTests : IGoalVerifier, IDisposable
{
    private const string Original = "private-version-1";
    private static readonly AgentInputReference Source = AgentInputReference.Create("material", "1", Original);
    private readonly TestDirectory directory = new();
    private readonly WriteScenario scenario = new();
    private string? available = Original;
    private int decisions;

    private AgentWorkflowHost Open(string version = "1")
    {
        var definition = new AgentDefinition("case", version, scenario.Limits, scenario.Access, this,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)], new ScriptedModel(Decide))
        {
            LoadInput = LoadAsync
        };
        return new AgentWorkflowHost(definition, Actor, directory.Open(), scenario.Clock);
    }

    private ValueTask<string?> LoadAsync(RunKey key, AgentInputReference reference, CancellationToken token)
    {
        Assert.Equal(new RunKey("case", Actor, Id), key);
        Assert.Equal("material", reference.Id);
        return ValueTask.FromResult(available);
    }

    private AgentProposal Decide(AgentContext context)
    {
        decisions++;
        return context.Writes.IsEmpty ? new WriteTool("save", "A") : new SubmitAnswer("saved-A", [2]);
    }

    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
        new(context.Input == new AgentInput(Source, Original) && context.Writes.Single().Value == candidate.Answer
            ? GoalVerdict.Accepted : GoalVerdict.Rejected);

    [Theory]
    [InlineData("1", "different")]
    [InlineData("2", Original)]
    public async Task ARequestCannotChangeVersionOrContent(string version, string replacement)
    {
        var start = await Open().StartWithInputAsync(Id, "save", Source);
        available = replacement;
        var other = AgentInputReference.Create(Source.Id, version, replacement);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open().StartWithInputAsync(Id, "save", other));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open().StartAsync(Id, "save", "1"));
        Assert.Equal(start.Version, (await Open().GetAsync(Id)).Version);
        Assert.Empty(scenario.Sends);
        Assert.Equal(0, decisions);
        available = Original;
        var replay = await Open().StartWithInputAsync(Id, "save", Source);
        Assert.Equal(start.RunId, replay.RunId);
        Assert.Equal(start.Deadline, replay.Deadline);
    }

    [Fact]
    public async Task ReopeningNeedsTheExactMaterialAndNeverReissuesAnUnconfirmedRequest()
    {
        var initial = await Open().StartWithInputAsync(Id, "save", Source);
        var prepared = await Open().StepAsync(Id, initial.Version);
        available = "private-version-2";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open().RunAsync(Id, prepared.Version));
        Assert.Empty(scenario.Sends);
        Assert.Equal(RunStatus.Incompatible, (await Open("2").RunAsync(Id, prepared.Version)).Status);
        available = Original;
        scenario.Send = request =>
        {
            scenario.Apply(request);
            throw new TimeoutException();
        };
        var pending = await Open().RunAsync(Id, prepared.Version);
        var request = Assert.Single(scenario.Sends);
        Assert.Equal(RunStatus.NeedsReconciliation, pending.Status);
        available = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Open().ReconcileAsync(Id, pending.Version, request.OperationId));
        Assert.Equal(pending.Version, (await Open().GetAsync(Id)).Version);
        Assert.Empty(scenario.Checks);
        available = Original;
        var found = await Open().ReconcileAsync(Id, pending.Version, request.OperationId);
        var final = await Open().RunAsync(Id, found.Version);
        Assert.Equal(RunStatus.Succeeded, final.Status);
        Assert.Equal(request, Assert.Single(scenario.Checks));
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Records);
        var stored = await directory.Open().ReadAsync(request.Scope, default);
        Assert.NotNull(stored);
        Assert.DoesNotContain(Original, stored.Payload);
        Assert.Contains(Source.ContentId, stored.Payload);
    }

    public void Dispose()
    {
        directory.Dispose();
        scenario.Dispose();
    }
}
