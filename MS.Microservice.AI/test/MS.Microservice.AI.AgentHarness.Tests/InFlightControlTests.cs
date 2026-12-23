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
        var other = new AgentKernel(definition, Actor, directory.Open(), scenario.Clock);
        var callback = new AfterCommitStore(directory.Open(), async entry =>
        {
            if (entry.Kind == RunEventKind.WriteReserved)
            {
                await other.PauseAsync(Id, entry.Version);
            }
        });
        var worker = new AgentKernel(definition, Actor, callback, scenario.Clock);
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
        var host = new AgentKernel(definition, Actor, directory.Open(), scenario.Clock);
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
        var restarted = new AgentKernel(definition, Actor, store, scenario.Clock);
        scenario.Clock.Advance(TimeSpan.FromMinutes(1));
        var result = await restarted.ReconcileAsync(Id, pending.Version, scenario.Sends[0].OperationId);
        Assert.Equal(RunStatus.Paused, result.Status);
        Assert.Single(scenario.Decisions);
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Records);
    }

    private sealed class Gate : IApprovalGate
    {
        public bool CanApprove(AgentIdentity reviewer, WriteRequest request) => reviewer == Reviewer;
        public ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token) =>
            ValueTask.FromResult(TargetVerdict.Current);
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
