using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class EvidenceAccessTests : IAgentAuthorization, IEvidenceAccess, IReconciliationAccess
{
    private bool canRun = true;
    private bool canUse = true;
    private bool canRead = true;

    public bool CanRun(AgentIdentity actor, string domain) => canRun && actor == Actor;
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => canUse;
    public bool CanReadEvidence(AgentIdentity actor, string domain, string tool, string argument) =>
        canRead && argument is "item" or "A";
    public bool CanReconcile(AgentIdentity inspector, WriteRequest request) =>
        inspector.SubjectId is "auditor" or "inspector" && request.Scope.Actor == Actor;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PermissionToReadPastEvidenceDoesNotImplyPermissionToExecute(bool durable)
    {
        using var directory = new TestDirectory();
        var query = new LookupTool("stock", _ =>
        {
            canUse = false;
            return "12";
        });
        var tool = new QueryTool(new ToolContract("stock", "1", "查库存", _ => true, _ => true), query);
        var script = new ScriptedModel(context => context.Observations.IsEmpty
            ? new ReadTool("stock", "item") : new SubmitAnswer("12", [2]));
        var definition = new AgentDefinition("stock", "1", new AgentLimits(5, 3, 0, 2, TimeSpan.FromMinutes(1)),
            this, new StockVerifier(), [tool], script);
        if (durable)
        {
            var host = new AgentKernel(definition, Actor, directory.Open());
            var start = await host.StartAsync(Id, "item", "1");
            Assert.Equal("12", (await host.RunAsync(Id, start.Version)).Answer?.Answer);
            canRead = false;
            canUse = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.GetAsync(Id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.ReplayAsync(Id));
        }
        else
        {
            var result = await new AgentLoop(definition, Actor).RunAsync("item");
            Assert.Equal("12", result.Answer?.Answer);
        }

        Assert.Empty(script.Calls[^1].AvailableTools);
        Assert.Single(query.Queries);
    }

    [Fact]
    public async Task CheckingAReceiptDoesNotConferTheRightToSignAManualConclusion()
    {
        using var directory = new TestDirectory();
        using var scenario = new WriteScenario();
        scenario.Send = request =>
        {
            scenario.Apply(request);
            throw new TimeoutException();
        };
        var definition = new AgentDefinition("write", "1", scenario.Limits, this, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)],
            new ScriptedModel(_ => new WriteTool("save", "A")), resultReview: scenario);
        var host = new AgentKernel(definition, Actor, directory.Open());
        var start = await host.StartAsync(Id, "save", "1");
        var pending = await host.RunAsync(Id, start.Version);
        canRun = false;
        var request = Assert.Single(scenario.Sends);
        var receipt = Receipt(request, WriteOutcome.Confirmed, "saved-A");
        var ticket = await host.GetReconciliationAsync(Id, Reviewer);
        var inspector = Reviewer with
        {
            SubjectId = "inspector"
        };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            host.ResolveAsAsync(Id, inspector, ticket, receipt, "case-1"));
        var foreign = Reviewer with
        {
            TenantId = "other"
        };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.GetReconciliationAsync(Id, foreign));
        var wrong = receipt with
        {
            OperationId = Guid.NewGuid()
        };
        await Assert.ThrowsAsync<ArgumentException>(() => host.ResolveAsAsync(Id, Reviewer, ticket, wrong, "case-1"));
        var result = await host.ResolveAsAsync(Id, Reviewer, ticket, receipt, "case-1");
        Assert.Equal(RunStatus.Running, result.Status);
        Assert.Equal(pending.Version + 1, result.Version);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.RunAsync(Id, result.Version));
        Assert.Empty(scenario.Checks);
        Assert.Single(scenario.Records);
        Assert.Single(scenario.Sends);
    }

    [Fact]
    public async Task LegacyPoliciesDoNotGainAnInspectorEntry()
    {
        using var scenario = new WriteScenario();
        scenario.Send = _ => throw new TimeoutException();
        await scenario.StartAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => scenario.Open().GetReconciliationAsync(Id, Reviewer));
        Assert.Empty(scenario.Checks);
    }
}
