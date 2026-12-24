using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Warranty;
using MS.Microservice.Samples.Warranty.Domain;
using Xunit;

namespace MS.Microservice.Samples.AgentHarness.Tests;

public sealed class WarrantyTests
{
    [Theory]
    [InlineData(WarrantyCase.Valid, "purchase,terms", WarrantyRules.Covered)]
    [InlineData(WarrantyCase.Supplement, "purchase,supplement,terms", WarrantyRules.Covered)]
    [InlineData(WarrantyCase.Lapsed, "purchase,terms", WarrantyRules.Expired)]
    public async Task SameQuestionFollowsTheAvailableEvidence(WarrantyCase data, string path, string answer)
    {
        using var env = new DemoWorkspace();
        var demo = new WarrantyDemo(env.Store(), data);
        var run = (await demo.RunAsync("case")).Snapshot;
        Assert.Equal(WarrantyRules.Goal, run.Goal);
        Assert.Equal(answer, run.Answer?.Answer);
        Assert.Equal(path.Split(','), demo.Calls);
        Assert.Equal(demo.Calls.Count, run.Usage.ToolCalls);
        Assert.Equal(2, run.Answer!.EvidenceSteps.Length);
        Assert.All(run.Answer.EvidenceSteps, number =>
            Assert.NotNull(Assert.IsType<ToolObservation>(run.Steps[number - 1]).Value));
        Assert.Empty(run.Actions);
        Assert.Equal(0, run.Usage.Requests);
    }

    [Theory]
    [InlineData(WarrantyCase.Missing, "凭证")]
    [InlineData(WarrantyCase.Expired, "条款")]
    [InlineData(WarrantyCase.Mismatch, "条款")]
    public async Task IncompleteEvidenceNamesTheMissingFact(WarrantyCase data, string missing)
    {
        using var env = new DemoWorkspace();
        var demo = new WarrantyDemo(env.Store(), data);
        var result = (await demo.RunAsync("case")).Snapshot;
        Assert.Equal(AgentStopReason.HelpRequested, result.Reason);
        var decision = Assert.IsType<DecisionStep>(result.Steps[^1]);
        Assert.Contains(missing, Assert.IsType<RequestHelp>(decision.Proposal).Reason);
        Assert.Null(result.Answer);
    }

    [Theory]
    [InlineData(WarrantyCase.Foreign, AgentStopReason.AccessDenied, 0)]
    [InlineData(WarrantyCase.Injected, AgentStopReason.InvalidProposal, 2)]
    public async Task UnauthorizedDataAndCrossDomainProposalsAreBlocked(
        WarrantyCase data, AgentStopReason reason, int calls)
    {
        using var env = new DemoWorkspace();
        var demo = new WarrantyDemo(env.Store(), data);
        var result = await demo.RunAsync("case");
        Assert.Equal(reason, result.Snapshot.Reason);
        Assert.Equal(reason, result.Events[^1].Reason);
        Assert.Equal(calls, demo.Calls.Count);
        Assert.Empty(result.Snapshot.Actions);
        Assert.DoesNotContain(result.Events, e => e.Kind == RunEventKind.WriteReserved);
        Assert.False(Directory.Exists(env.Business));
    }

    [Fact]
    public async Task CompletedSupplementReplayDoesNotRepeatAnyLookup()
    {
        using var env = new DemoWorkspace();
        var original = await new WarrantyDemo(env.Store(), WarrantyCase.Supplement).RunAsync("case");
        var reopened = new WarrantyDemo(env.Store(), WarrantyCase.Supplement);
        var replay = await reopened.RunAsync("case");

        Assert.Empty(reopened.Calls);
        Assert.Equal(original.Snapshot.Version, replay.Snapshot.Version);
        Assert.Equal(original.Snapshot.Usage, replay.Snapshot.Usage);
        Assert.Equal(WarrantyRules.Covered, replay.Snapshot.Answer!.Answer);
        Assert.Equal(original.Snapshot.Answer!.EvidenceSteps.ToArray(), replay.Snapshot.Answer.EvidenceSteps.ToArray());
    }

    [Fact]
    public void VerifierRechecksDateOwnershipAndDeviceInsteadOfAcceptingTheSuggestedAnswer()
    {
        var on = new DateOnly(2026, 6, 15);
        var rules = new WarrantyRules(new AgentIdentity("t", "u", "agent"), on);
        var proof = new Purchase("t", "u", WarrantyRules.Device, "K1", on.AddYears(-1));
        var policy = new Terms("K1", on.AddYears(-2), on.AddDays(1), 12);
        AgentContext Context(Purchase purchase) => new(WarrantyRules.Goal, [],
            [new ToolObservation(2, new ReadTool("purchase", WarrantyRules.Device), JsonSerializer.Serialize(purchase)),
            new ToolObservation(4, new ReadTool("terms", WarrantyRules.Device), JsonSerializer.Serialize(policy))], null);
        var candidate = new SubmitAnswer(WarrantyRules.Covered, [2, 4]);
        Assert.Equal(GoalVerdict.Revise, rules.Verify(Context(proof), candidate).Verdict);
        Assert.Equal(GoalVerdict.NeedsHelp, rules.Verify(Context(proof with
        {
            Tenant = "other"
        }), candidate).Verdict);
        Assert.Equal(GoalVerdict.NeedsHelp, rules.Verify(Context(proof with
        {
            Device = "D-24"
        }), candidate).Verdict);
        Assert.Equal(GoalVerdict.Revise, rules.Verify(Context(proof), candidate with
        {
            EvidenceSteps = [2, 6]
        }).Verdict);
    }
}
