using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class SafeWriteTests : IDisposable
{
    private readonly WriteScenario scenario = new();

    [Fact]
    public async Task AnUnreadableReceiptCannotProveThatAWriteWasNotApplied()
    {
        scenario.Match = (_, _) => throw new InvalidOperationException("private");
        var pending = await scenario.StartAsync();
        Assert.Equal(RunStatus.NeedsReconciliation, pending.Status);
        Assert.Null(pending.ExecutionId);
        Assert.Empty(pending.Steps.OfType<WriteObservation>());
        scenario.Match = null;
        var request = Assert.Single(scenario.Sends);
        var checkedRun = await scenario.Open().ReconcileAsync(Id, pending.Version, request.OperationId);
        Assert.Equal(WriteStatus.Confirmed, Assert.Single(checkedRun.Actions).Status);
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Records);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PauseDuringSendSurvivesRestartAndAllowsOnlyNecessaryChecks(bool lost, bool cancel)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Send = async request =>
        {
            var receipt = scenario.Apply(request);
            entered.SetResult();
            await release.Task;
            return lost ? throw new TimeoutException() : receipt;
        };
        var running = scenario.StartAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var kernel = scenario.Open();
        var sending = await kernel.GetAsync(Id);
        var paused = await kernel.PauseAsync(Id, sending.Version);
        if (cancel)
        {
            await kernel.CancelAsync(Id, paused.Version);
        }

        release.SetResult();
        var result = await running;
        Assert.True(paused.PauseRequested);
        Assert.Equal(sending.ExecutionId, paused.ExecutionId);
        Assert.True((await scenario.Open().GetAsync(Id)).PauseRequested);
        if (lost)
        {
            Assert.Equal(RunStatus.NeedsReconciliation, result.Status);
            var waiting = await scenario.Open().ResumeAsync(Id, result.Version);
            Assert.Equal(result.Version, waiting.Version);
            result = await scenario.Open().ReconcileAsync(Id, waiting.Version, scenario.Sends[0].OperationId);
            Assert.Single(scenario.Checks);
        }

        Assert.Equal(cancel ? RunStatus.Cancelled : RunStatus.Paused, result.Status);
        Assert.Single(result.Steps.OfType<WriteObservation>());
        Assert.Equal(result.Version, (await kernel.RunAsync(Id, result.Version)).Version);
        Assert.Single(scenario.Decisions);
        var resumed = await kernel.ResumeAsync(Id, result.Version);
        var final = await kernel.RunAsync(Id, resumed.Version);
        Assert.Equal(cancel ? RunStatus.Cancelled : RunStatus.Succeeded, final.Status);
        Assert.Single(scenario.Records);
        Assert.Single(scenario.Sends);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("wrong-key")]
    [InlineData("wrong-digest")]
    [InlineData("wrong-value")]
    [InlineData("bad-contract")]
    public async Task MissingOrMismatchedReceiptRequiresLookupBeforeCompletion(string problem)
    {
        scenario.Send = request =>
        {
            var result = scenario.Apply(request);
            return ValueTask.FromResult(problem switch
            {
                "wrong-key" => result with { OperationId = Guid.NewGuid() },
                "wrong-digest" => result with { RequestDigest = "other" },
                "wrong-value" => result with { Value = "saved-B" },
                "bad-contract" => result with { Value = "untrusted" },
                _ => throw new TimeoutException("不应传递给模型")
            });
        };
        var waiting = await scenario.StartAsync();
        Assert.Equal(RunStatus.NeedsReconciliation, waiting.Status);
        Assert.Null(waiting.Answer);
        Assert.Single(scenario.Decisions);
        var original = Assert.Single(scenario.Sends);
        var kernel = scenario.Open();
        var noChange = await kernel.ResumeAsync(Id, waiting.Version);
        Assert.Equal(waiting.Version, noChange.Version);
        Assert.Equal(waiting.Version, (await kernel.RunAsync(Id, waiting.Version)).Version);
        Assert.Equal(waiting.Version, (await kernel.ReconcileAsync(Id, waiting.Version, Guid.NewGuid())).Version);
        Assert.Empty(scenario.Checks);
        var checkedRun = await kernel.ReconcileAsync(Id, waiting.Version, original.OperationId);
        await kernel.ReconcileAsync(Id, waiting.Version, original.OperationId);
        var final = await scenario.Open().RunAsync(Id, checkedRun.Version);
        Assert.Equal("saved-A", final.Answer?.Answer);
        Assert.Null(Assert.Single(final.Steps.OfType<WriteObservation>()).ApprovalId);
        Assert.Equal(original, Assert.Single(scenario.Checks));
        Assert.Single(scenario.Records);
        Assert.Single(scenario.Sends);
        Assert.Equal(1, final.Usage.ToolCalls);
        Assert.Equal(2, scenario.Decisions.Count);
        Assert.Equal(WriteStatus.Confirmed, Assert.Single(final.Actions).Status);
        var audit = await kernel.ReplayAsync(Id);
        Assert.Equal([RunEventKind.Prepared, RunEventKind.WriteReserved, RunEventKind.WriteRecorded,
            RunEventKind.LookupReserved, RunEventKind.LookupRecorded],
            audit.Events.Where(e => e.OperationId == original.OperationId).Select(e => e.Kind));
    }

    [Fact]
    public async Task OnlyProvenAbsenceCanEnableAnIdenticalRetry()
    {
        scenario.Send = r => ValueTask.FromResult(Receipt(r, WriteOutcome.Unknown));
        var initial = await scenario.StartAsync();
        var request = Assert.Single(scenario.Sends);
        var uncertain = await scenario.Open().ReconcileAsync(Id, initial.Version, request.OperationId);
        Assert.Equal(RunStatus.NeedsReconciliation, uncertain.Status);
        Assert.Single(scenario.Sends);
        scenario.Lookup = r => Receipt(r, WriteOutcome.NotApplied);
        var ready = await scenario.Open().ReconcileAsync(Id, uncertain.Version, request.OperationId);
        Assert.Equal(RunStatus.Running, ready.Status);
        Assert.Single(scenario.Sends);
        scenario.Send = null;
        var final = await scenario.Open().RunAsync(Id, ready.Version);
        Assert.Equal(RunStatus.Succeeded, final.Status);
        Assert.Equal(2, scenario.Sends.Count);
        Assert.Equal(request, scenario.Sends[1]);
        Assert.Single(scenario.Records);
        Assert.Equal(2, final.Usage.ToolCalls);
        var action = Assert.Single(final.Actions);
        Assert.Equal(2, action.Attempts);
        Assert.Equal(2, action.Lookups);
    }

    [Theory]
    [InlineData("window", AgentStopReason.IdempotencyExpired)]
    [InlineData("budget", AgentStopReason.ToolLimitReached)]
    [InlineData("deadline", AgentStopReason.DeadlineReached)]
    public async Task ProvenAbsenceDoesNotOverrideOtherLimits(string limit, AgentStopReason reason)
    {
        scenario.Limits = scenario.Limits with
        {
            MaxToolCalls = limit == "budget" ? 1 : 3,
            Timeout = limit == "deadline" ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(1)
        };
        scenario.Send = r => ValueTask.FromResult(Receipt(r, WriteOutcome.Unknown));
        scenario.Lookup = r => Receipt(r, WriteOutcome.NotApplied);
        var first = await scenario.StartAsync();
        scenario.Clock.Advance(TimeSpan.FromMinutes(limit == "window" ? 10 : 1));
        var result = await scenario.Open().ReconcileAsync(Id, first.Version, scenario.Sends[0].OperationId);
        var stopped = await scenario.Open().RunAsync(Id, result.Version);
        Assert.Equal(reason, stopped.Reason);
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Checks);
        Assert.Empty(scenario.Records);
    }

    [Theory]
    [InlineData("A", AgentStopReason.NoProgress)]
    [InlineData("B", AgentStopReason.IntentConflict)]
    public async Task RepeatedIntentCannotGetANewKey(string next, AgentStopReason expected)
    {
        scenario.Decide = context => new WriteTool("save", context.Writes.Count == 0 ? "A" : next);
        var stopped = await scenario.StartAsync();
        Assert.Equal(expected, stopped.Reason);
        Assert.Single(stopped.Actions);
        Assert.Single(scenario.Records);
        Assert.Single(scenario.Sends);
    }

    [Fact]
    public async Task PendingResultSleepsUntilWakeAndExpiredLookupRequiresTrustedReview()
    {
        scenario.Send = request => ValueTask.FromResult(Receipt(request, WriteOutcome.Pending)
            with
        {
            CheckAfter = scenario.Clock.GetUtcNow().AddMinutes(1)
        });
        var waiting = await scenario.StartAsync();
        var original = Assert.Single(scenario.Sends);
        Assert.Equal(RunStatus.WaitingExternal, waiting.Status);
        var kernel = scenario.Open();
        var early = await kernel.ReconcileAsync(Id, waiting.Version, original.OperationId);
        Assert.Equal(waiting.Version, early.Version);
        Assert.Empty(scenario.Checks);
        scenario.Clock.Advance(TimeSpan.FromMinutes(30));
        var late = await kernel.ReconcileAsync(Id, waiting.Version, original.OperationId);
        Assert.Equal(RunStatus.NeedsReconciliation, late.Status);
        Assert.Empty(scenario.Checks);
        var receipt = scenario.Apply(original);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            kernel.ResolveAsync(Id, late.Version, Actor, receipt, "invoice-1"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            kernel.ResolveAsync(Id, late.Version, Reviewer, receipt with
            {
                Value = "saved-B"
            }, "invoice-1"));
        var reviewed = await kernel.ResolveAsync(Id, late.Version, Reviewer, receipt, "invoice-1");
        var final = await kernel.RunAsync(Id, reviewed.Version);
        Assert.Equal(RunStatus.Succeeded, final.Status);
        Assert.Equal(Reviewer, Assert.Single(final.Actions).Review?.Reviewer);
        Assert.Single(scenario.Sends);
    }

    [Fact]
    public async Task UnknownChecksAreBoundedAndManualAbsenceNeverResends()
    {
        scenario.Send = _ => throw new TimeoutException();
        var run = await scenario.StartAsync();
        var request = Assert.Single(scenario.Sends);
        for (var i = 0; i < 4; i++)
        {
            run = await scenario.Open().ReconcileAsync(Id, run.Version, request.OperationId);
        }

        Assert.Equal(2, scenario.Checks.Count);
        Assert.Equal(RunStatus.NeedsReconciliation, run.Status);
        var result = await scenario.Open().ResolveAsync(Id, run.Version, Reviewer,
            Receipt(request, WriteOutcome.NotApplied), "report");
        Assert.Equal(AgentStopReason.WriteRejected, result.Reason);
        Assert.Single(scenario.Sends);
    }

    [Fact]
    public async Task CancellationDuringWriteKeepsTheEffectUntilReconciled()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Send = async request =>
        {
            scenario.Apply(request);
            started.SetResult();
            await release.Task;
            throw new TimeoutException();
        };
        var running = scenario.StartAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var kernel = scenario.Open();
        var inFlight = await kernel.GetAsync(Id);
        Assert.True((await kernel.CancelAsync(Id, inFlight.Version)).CancelRequested);
        release.SetResult();
        var waiting = await running;
        Assert.Equal(RunStatus.NeedsReconciliation, waiting.Status);
        var stopped = await kernel.ReconcileAsync(Id, waiting.Version, scenario.Sends[0].OperationId);
        Assert.Equal(RunStatus.Cancelled, stopped.Status);
        Assert.Single(stopped.Steps.OfType<WriteObservation>());
        Assert.Single(scenario.Records);
        Assert.Single(scenario.Decisions);
        Assert.Single(scenario.Sends);
    }

    [Fact]
    public async Task RejectionCannotBecomeEvidenceOrAnImplicitRetry()
    {
        scenario.Send = request => ValueTask.FromResult(Receipt(request, WriteOutcome.Rejected));
        var stopped = await scenario.StartAsync();
        Assert.Equal(AgentStopReason.WriteRejected, stopped.Reason);
        Assert.Empty(stopped.Steps.OfType<WriteObservation>());
        Assert.Empty(scenario.Records);
        Assert.Single(scenario.Sends);
    }

    [Fact]
    public async Task ReadProposalOrInMemoryEntryCannotExecuteAWrite()
    {
        Assert.Throws<ArgumentException>(() => new ReadOnlyAgent(scenario.Definition(), Actor));
        scenario.Decide = _ => new ReadTool("save", "A");
        Assert.Equal(AgentStopReason.InvalidProposal, (await scenario.StartAsync()).Reason);
        Assert.Empty(scenario.Sends);
    }

    public void Dispose() => scenario.Dispose();
}
