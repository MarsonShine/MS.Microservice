using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.AgentHarness.Hosting;
using MS.Microservice.Samples.Warranty;
using MS.Microservice.Samples.Warranty.Domain;
using Xunit;

namespace MS.Microservice.Samples.AgentHarness.Tests;

public sealed class HelpTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiagnosticsRedactUnconfirmedToolNamesEvenInOldSnapshots(bool write)
    {
        using var env = new DemoWorkspace();
        var replay = await new WarrantyDemo(env.Store(), WarrantyCase.Missing).RunAsync("legacy");
        var known = replay.Snapshot.Steps.OfType<ToolObservation>().First();
        var step = new DecisionStep(replay.Snapshot.Steps.Length + 1, write
            ? new WriteTool("private-write", "private-argument")
            : new ReadTool("private-read", "private-query"));
        var snapshot = replay.Snapshot with
        {
            Steps = replay.Snapshot.Steps.Add(step),
            Status = RunStatus.Failed,
            Reason = AgentStopReason.InvalidProposal
        };

        var text = Diagnostics.Describe(new RunReplay(snapshot, replay.Events));
        Assert.DoesNotContain("private-", text);
        Assert.Contains("未确认工具", text);
        Assert.Contains(known.Request.ToolName, text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferIncludesActionableHelpWithoutForwardingPrivateText(bool verifier)
    {
        using var env = new DemoWorkspace();
        var demo = new WarrantyDemo(env.Store(), WarrantyCase.Missing);
        var run = await demo.RunAsync("case");
        var snapshot = run.Snapshot;
        var number = snapshot.Steps.Length;
        var last = verifier
            ? new DecisionStep(number, new SubmitAnswer("private-answer", [2]),
                new GoalVerification(GoalVerdict.NeedsHelp, "private-note"))
            : new DecisionStep(number, new RequestHelp("private-note"));
        var transfer = snapshot with
        {
            Steps = snapshot.Steps.SetItem(number - 1, last)
        };
        var text = Diagnostics.Describe(new RunReplay(transfer, run.Events));
        var output = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("HelpRequested", output.GetProperty("Reason").GetString());
        Assert.False(output.TryGetProperty("Answer", out _));
        Assert.DoesNotContain("private-", text);
        Assert.Contains("人工", output.GetProperty("Help").GetString());

        var message = verifier ? WarrantyRules.CheckOwnership : WarrantyScript.MissingProof;
        var allowed = verifier
            ? new DecisionStep(number, last.Proposal, new GoalVerification(GoalVerdict.NeedsHelp, message))
            : new DecisionStep(number, new RequestHelp(message));
        var safe = snapshot with
        {
            Steps = snapshot.Steps.SetItem(number - 1, allowed)
        };
        var json = Diagnostics.Describe(new RunReplay(safe, run.Events), null, null, [message]);
        Assert.Equal(message, JsonSerializer.Deserialize<JsonElement>(json).GetProperty("Help").GetString());
    }
}
