using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class ApprovalTests : IApprovalGate, IDisposable
{
    private readonly WriteScenario scenario = new();
    private bool mayApprove = true;
    private TargetVerdict target = TargetVerdict.Current;
    private int checks;

    private AgentKernel Open() => scenario.Open(new ApprovalTool(Contract, scenario,
        scenario.Policy with
        {
            IdempotencyWindow = TimeSpan.Zero
        }, this, TimeSpan.FromMinutes(5)));

    public bool CanApprove(AgentIdentity reviewer, WriteRequest request) =>
        mayApprove && reviewer.SubjectId == Reviewer.SubjectId;

    public ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token)
    {
        checks++;
        return ValueTask.FromResult(target);
    }

    private async Task<ApprovalPreview> RequestAsync()
    {
        var kernel = Open();
        var start = await kernel.StartAsync(Id, "save", "input");
        var pending = await kernel.RunAsync(Id, start.Version);
        Assert.Equal(RunStatus.WaitingApproval, pending.Status);
        Assert.Empty(scenario.Sends);
        return await Open().GetApprovalAsync(Id, Reviewer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrMismatchedPortCannotAuthorizeWrite(bool missing)
    {
        var preview = await RequestAsync();
        var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(scenario.SnapshotPath))!;
        var state = file["State"]!;
        var payload = System.Text.Json.Nodes.JsonNode.Parse(state["Payload"]!.GetValue<string>())!;
        var wait = payload["Wait"]!;
        Assert.Equal(preview.ApprovalId, wait["ApprovalId"]!.GetValue<Guid>());
        Assert.DoesNotContain(preview.Request.Plan.Preview, wait["Payload"]!.ToJsonString());
        if (missing)
        {
            payload["Wait"] = null;
        }
        else
        {
            wait["RequestId"] = Guid.NewGuid().ToString();
        }

        state["Payload"] = payload.ToJsonString();
        await File.WriteAllTextAsync(scenario.SnapshotPath, file.ToJsonString());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve));
        Assert.Empty(scenario.Sends);
        Assert.Equal(0, checks);
    }

    [Fact]
    public async Task ApprovalSurvivesReopeningAndOnlyOneDecisionIsConsumed()
    {
        var preview = await RequestAsync();
        Assert.Equal("保存 A", preview.Request.Plan.Preview);
        Assert.Equal("v1", preview.Request.Plan.TargetVersion);
        Assert.Equal(Actor, preview.Request.Scope.Actor);
        Assert.Equal(preview.Request.Digest(), preview.RequestDigest);
        Assert.Equal(preview.Version, (await Open().ResumeAsync(Id, preview.Version)).Version);
        Assert.Equal(RunStatus.WaitingApproval, (await Open().StepAsync(Id, preview.Version)).Status);
        Assert.Empty(scenario.Sends);

        var decisions = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve)));
        Assert.Single(decisions.Select(d => d.Version).Distinct());
        Assert.Equal(ApprovalChoice.Approve, (await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Decline)).Choice);
        Assert.Empty(scenario.Sends);
        Assert.Equal(0, checks);
        var checkedRun = await Open().StepAsync(Id, decisions[0].Version);
        Assert.Equal(1, checks);
        Assert.Empty(scenario.Sends);
        var sent = await Open().StepAsync(Id, checkedRun.Version);
        Assert.Equal(preview.Request, Assert.Single(scenario.Sends));
        Assert.Equal(preview.ApprovalId, Assert.Single(sent.Steps.OfType<WriteObservation>()).ApprovalId);
        Assert.NotNull(Assert.Single(sent.Actions).Approval?.ConsumedAt);
        var final = await Open().RunAsync(Id, sent.Version);
        var repeated = await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        Assert.Equal(final.Version, repeated.Version);
        Assert.Single(scenario.Records);
        Assert.Equal(RunStatus.Succeeded, final.Status);
        Assert.Equal(2, final.Usage.ToolCalls);
        var events = (await Open().ReplayAsync(Id)).Events;
        Assert.Single(events, e => e.Kind == RunEventKind.ApprovalDecided);
        Assert.Single(events, e => e.Kind == RunEventKind.WriteReserved);
        Assert.Equal([RunEventKind.ApprovalRequested, RunEventKind.ApprovalDecided, RunEventKind.TargetReserved,
            RunEventKind.TargetRecorded, RunEventKind.WriteReserved, RunEventKind.WriteRecorded],
            events.Where(e => e.ApprovalId == preview.ApprovalId).Select(e => e.Kind));
    }

    [Fact]
    public async Task WrongScopeOrRewrittenContentCannotApprove()
    {
        var preview = await RequestAsync();
        foreach (var outsider in new[] { Actor, Reviewer with { TenantId = "other" } })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Open().GetApprovalAsync(Id, outsider));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Open().DecideAsync(Id, outsider, preview, ApprovalChoice.Approve));
        }

        var request = preview.Request;
        foreach (var changed in new[]
        {
            request with { Plan = request.Plan with { Payload = "B" } },
            request with { Plan = request.Plan with { TargetVersion = "v2" } },
            request with { Scope = request.Scope with { Domain = "other" } },
            request with { RunId = Guid.NewGuid() },
            request with { OperationId = Guid.NewGuid() },
            request with { Argument = "B" },
            request with { ToolVersion = "v2" }
        })
        {
            var forged = preview with
            {
                Request = changed,
                RequestDigest = changed.Digest()
            };
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Open().DecideAsync(Id, Reviewer, forged, ApprovalChoice.Approve));
        }

        var stale = preview with
        {
            Version = preview.Version - 1
        };
        var ignored = await Open().DecideAsync(Id, Reviewer, stale, ApprovalChoice.Approve);
        Assert.Null(ignored.Choice);
        Assert.Equal(RunStatus.WaitingApproval, ignored.Status);
        Assert.Empty(scenario.Sends);
    }

    [Theory]
    [InlineData("decline", AgentStopReason.ApprovalDeclined)]
    [InlineData("expire", AgentStopReason.ApprovalExpired)]
    [InlineData("wakeup", AgentStopReason.ApprovalExpired)]
    [InlineData("cancel", AgentStopReason.Cancelled)]
    public async Task DenialExpirationAndCancellationStopAllExecution(string mode, AgentStopReason reason)
    {
        var preview = await RequestAsync();
        if (mode is "expire" or "wakeup")
        {
            scenario.Clock.Advance(TimeSpan.FromMinutes(5));
        }

        if (mode == "wakeup")
        {
            await Open().RunAsync(Id, preview.Version);
        }
        else if (mode == "cancel")
        {
            await Open().CancelAsync(Id, preview.Version);
        }
        else
        {
            await Open().DecideAsync(Id, Reviewer, preview, mode == "decline" ? ApprovalChoice.Decline : ApprovalChoice.Approve);
        }

        var late = await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        Assert.Equal(reason, (await Open().RunAsync(Id, late.Version)).Reason);
        Assert.Empty(scenario.Sends);
        Assert.Equal(0, checks);
    }

    [Theory]
    [InlineData("reviewer", AgentStopReason.AccessDenied)]
    [InlineData("operator", AgentStopReason.AccessDenied)]
    [InlineData("after-check", AgentStopReason.AccessDenied)]
    [InlineData("expired", AgentStopReason.ApprovalExpired)]
    [InlineData("blocked", AgentStopReason.TargetBlocked)]
    [InlineData("budget", AgentStopReason.ToolLimitReached)]
    public async Task GrantDoesNotOverrideLiveConstraints(string cause, AgentStopReason reason)
    {
        if (cause == "budget")
        {
            scenario.Limits = scenario.Limits with
            {
                MaxToolCalls = 1
            };
        }

        var preview = await RequestAsync();
        var approved = await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        var version = approved.Version;
        if (cause is "after-check" or "expired")
        {
            version = (await Open().StepAsync(Id, version)).Version;
        }

        mayApprove = cause is not ("reviewer" or "after-check");
        scenario.Access.ToolsEnabled = cause != "operator";
        if (cause == "blocked")
        {
            target = TargetVerdict.Blocked;
        }
        else if (cause == "expired")
        {
            scenario.Clock.Advance(TimeSpan.FromMinutes(5));
        }

        var stopped = await Open().RunAsync(Id, version);
        Assert.Equal(reason, stopped.Reason);
        Assert.Empty(scenario.Sends);
        Assert.Empty(scenario.Records);
    }

    [Fact]
    public async Task ChangedTargetReturnsToDecisionAndRetiresTheOldApproval()
    {
        var preview = await RequestAsync();
        var approved = await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        target = TargetVerdict.Changed;
        var invalidated = await Open().StepAsync(Id, approved.Version);
        Assert.Equal(WriteStatus.Superseded, Assert.Single(invalidated.Actions).Status);
        Assert.IsType<TargetChangedStep>(invalidated.Steps[^1]);
        scenario.Decide = context => new RequestHelp(context.Feedback!);
        var stopped = await Open().RunAsync(Id, invalidated.Version);
        Assert.Equal(AgentStopReason.HelpRequested, stopped.Reason);
        Assert.Contains("重新查询", scenario.Decisions[^1].Feedback);
        Assert.Empty(scenario.Sends);
    }

    [Fact]
    public async Task UnknownHighRiskWriteNeverReusesConsumedGrant()
    {
        scenario.Send = _ => throw new TimeoutException();
        var preview = await RequestAsync();
        var approved = await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        var pending = await Open().RunAsync(Id, approved.Version);
        Assert.Equal(RunStatus.NeedsReconciliation, pending.Status);
        scenario.Lookup = r => Receipt(r, WriteOutcome.NotApplied);
        var result = await Open().ReconcileAsync(Id, pending.Version, preview.Request.OperationId);
        await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        Assert.Equal(AgentStopReason.WriteRejected, (await Open().RunAsync(Id, result.Version)).Reason);
        Assert.Single(scenario.Sends);
        Assert.Empty(scenario.Records);
    }

    [Fact]
    public async Task ConditionalWriteCanDetectAChangeAfterThePreflightCheck()
    {
        var preview = await RequestAsync();
        var approved = await Open().DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        var validated = await Open().StepAsync(Id, approved.Version);
        Assert.Empty(scenario.Sends);
        scenario.Send = request => ValueTask.FromResult(Receipt(request, WriteOutcome.TargetChanged));
        var changed = await Open().StepAsync(Id, validated.Version);
        var old = Assert.Single(changed.Actions);
        Assert.Equal(WriteStatus.Superseded, old.Status);
        Assert.NotNull(old.Approval?.ConsumedAt);
        Assert.Empty(changed.Steps.OfType<WriteObservation>());
        Assert.Empty(scenario.Records);
        Assert.Equal(AgentStopReason.NoProgress, (await Open().RunAsync(Id, changed.Version)).Reason);
        Assert.Single(scenario.Sends);
    }

    public void Dispose() => scenario.Dispose();
}
