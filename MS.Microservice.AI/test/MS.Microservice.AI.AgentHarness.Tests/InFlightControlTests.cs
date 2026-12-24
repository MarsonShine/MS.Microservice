using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class InFlightControlTests
{
    [Fact]
    public async Task PauseAfterClaimButBeforeDispatchRequiresAnotherApprovalForTheSameOperation()
    {
        using var scenario = new WriteScenario();
        using var directory = new TestDirectory();
        var registration = new ApprovalTool(Contract, scenario, scenario.Policy, new Gate(), TimeSpan.FromMinutes(5));
        var definition = scenario.Definition(registration);
        var other = new AgentWorkflowHost(definition, Actor, directory.Open(), scenario.Clock);
        var callback = new AfterCommitStore(directory.Open(), async entry =>
        {
            if (entry.Kind == RunEventKind.WriteReserved)
            {
                await other.PauseAsync(Id, entry.Version);
            }
        });
        var worker = new AgentWorkflowHost(definition, Actor, callback, scenario.Clock);
        var initial = await worker.StartAsync(Id, "save", "1");
        await worker.RunAsync(Id, initial.Version);
        var preview = await other.GetApprovalAsync(Id, Reviewer);
        var approved = await other.DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        var paused = await worker.RunAsync(Id, approved.Version);
        Assert.Equal(RunStatus.Paused, paused.Status);
        Assert.Empty(scenario.Sends);
        var waiting = await other.ResumeAsync(Id, paused.Version);
        Assert.Equal(RunStatus.WaitingApproval, waiting.Status);
        var replacement = await other.GetApprovalAsync(Id, Reviewer);
        Assert.NotEqual(preview.ApprovalId, replacement.ApprovalId);
        Assert.Equal(preview.Request, replacement.Request);
        Assert.Equal(preview.ExpiresAt, replacement.ExpiresAt);
        var permission = await other.DecideAsync(Id, Reviewer, replacement, ApprovalChoice.Approve);
        var result = await other.RunAsync(Id, permission.Version);
        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.Equal(preview.Request, Assert.Single(scenario.Sends));
        Assert.Single(scenario.Records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseWhileWaitingOrCheckingPrecedesAnyNewDecision(bool checking)
    {
        using var scenario = new WriteScenario();
        using var directory = new TestDirectory();
        var definition = scenario.Definition();
        var host = new AgentWorkflowHost(definition, Actor, directory.Open(), scenario.Clock);
        scenario.Send = request =>
        {
            scenario.Apply(request);
            return ValueTask.FromResult(Receipt(request, WriteOutcome.Pending) with
            {
                CheckAfter = scenario.Clock.GetUtcNow().AddMinutes(1)
            });
        };
        var start = await host.StartAsync(Id, "save", "1");
        var pending = await host.RunAsync(Id, start.Version);
        Assert.Equal(RunStatus.WaitingExternal, pending.Status);
        if (!checking)
        {
            pending = await host.PauseAsync(Id, pending.Version);
            Assert.True(pending.PauseRequested);
            Assert.Equal(RunStatus.WaitingExternal, pending.Status);
        }

        var store = new AfterCommitStore(directory.Open(), async entry =>
        {
            if (checking && entry.Kind == RunEventKind.LookupReserved)
            {
                await host.PauseAsync(Id, entry.Version);
            }
        });
        var restarted = new AgentWorkflowHost(definition, Actor, store, scenario.Clock);
        scenario.Clock.Advance(TimeSpan.FromMinutes(1));
        var result = await restarted.ReconcileAsync(Id, pending.Version, scenario.Sends[0].OperationId);
        Assert.Equal(RunStatus.Paused, result.Status);
        Assert.Single(scenario.Decisions);
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Records);
    }

    [Theory]
    [InlineData(RunEventKind.Reserved)]
    [InlineData(RunEventKind.TargetReserved)]
    [InlineData(RunEventKind.WriteReserved)]
    [InlineData(RunEventKind.LookupReserved)]
    public async Task LosingAClaimDuringCommitPreventsDispatch(RunEventKind interruptAt)
    {
        using var scenario = new WriteScenario();
        using var directory = new TestDirectory();
        var gate = new Gate();
        var registration = new ApprovalTool(Contract, scenario, scenario.Policy, gate, TimeSpan.FromMinutes(5));
        var definition = scenario.Definition(registration);
        var host = new AgentWorkflowHost(definition, Actor, directory.Open(), scenario.Clock);
        var store = new AfterCommitStore(directory.Open(), async entry =>
        {
            if (entry.Kind == interruptAt)
            {
                await host.RecoverAsync(Id, entry.Version, entry.ExecutionId!.Value);
            }
        });
        scenario.Send = request =>
        {
            scenario.Apply(request);
            throw new TimeoutException();
        };
        var worker = new AgentWorkflowHost(definition, Actor, store, scenario.Clock);
        var start = await worker.StartAsync(Id, "save", "1");
        var run = await worker.RunAsync(Id, start.Version);
        if (interruptAt != RunEventKind.Reserved)
        {
            var preview = await host.GetApprovalAsync(Id, Reviewer);
            var approved = await host.DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
            run = await worker.RunAsync(Id, approved.Version);
            if (interruptAt == RunEventKind.LookupReserved)
            {
                run = await worker.ReconcileAsync(Id, run.Version, preview.Request.OperationId);
            }
        }

        var replay = await host.ReplayAsync(Id);
        Assert.Null(run.ExecutionId);
        Assert.Equal(replay.Snapshot.Version, run.Version);
        Assert.Equal(RunEventKind.Interrupted, replay.Events[^1].Kind);
        Assert.Equal(interruptAt, replay.Events[^2].Kind);
        Assert.Equal(replay.Events[^2].ExecutionId, replay.Events[^1].ExecutionId);
        Assert.Equal(interruptAt == RunEventKind.Reserved ? 0 : 1, scenario.Decisions.Count);
        Assert.Equal(interruptAt is RunEventKind.Reserved or RunEventKind.TargetReserved ? 0 : 1, gate.Checks);
        Assert.Equal(interruptAt == RunEventKind.LookupReserved ? 1 : 0, scenario.Sends.Count);
        Assert.Equal(scenario.Sends.Count, scenario.Records.Count);
        Assert.Empty(scenario.Checks);
    }

    private sealed class Gate : IApprovalGate
    {
        internal int Checks
        {
            get; private set;
        }

        public bool CanApprove(AgentIdentity reviewer, WriteRequest request) => reviewer == Reviewer;
        public ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token)
        {
            Checks++;
            return ValueTask.FromResult(TargetVerdict.Current);
        }
    }
}

internal sealed class AfterCommitStore(IRunStore store, Func<RunEvent, Task> after) : IRunStore
{
    public ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token) => store.ReadAsync(key, token);

    public async ValueTask<bool> TryCommitAsync(RunKey key, long version, StoredRun next, RunEvent entry,
        CancellationToken token)
    {
        var saved = await store.TryCommitAsync(key, version, next, entry, token);
        if (saved)
        {
            await after(entry);
        }

        return saved;
    }

    public ValueTask<ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key, long version, CancellationToken token) =>
        store.ReadEventsAsync(key, version, token);
}
