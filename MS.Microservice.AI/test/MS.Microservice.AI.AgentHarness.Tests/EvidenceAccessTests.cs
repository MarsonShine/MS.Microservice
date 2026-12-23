using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class EvidenceAccessTests : IAgentAuthorization, IEvidenceAccess, IWriteRecoveryAccess, IResultReview
{
    private bool canRun = true;
    private bool canUse = true;
    private bool canRead = true;
    private bool canInspect = true;
    private bool canReview = true;
    private WriteRecoveryTicket? stopped;

    public bool HasStopped(WriteRecoveryTicket ticket) => stopped == ticket;
    public bool CanRecover(AgentIdentity inspector, WriteRequest request) => inspector == Reviewer;

    public bool CanReview(AgentIdentity reviewer, WriteRequest request) => canReview && reviewer == Reviewer;

    public bool CanRun(AgentIdentity actor, string domain) => canRun && actor == Actor;
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => canUse;
    public bool CanReadEvidence(AgentIdentity actor, string domain, string tool, string argument) =>
        canRead && argument is "item" or "A";
    public bool CanReconcile(AgentIdentity inspector, WriteRequest request) =>
        canInspect && inspector.SubjectId is "auditor" or "inspector" && request.Scope.Actor == Actor;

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

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InterruptedOperationsRetainControlsAndRejectLateReceipts(bool lookup, bool cancel)
    {
        using var directory = new TestDirectory();
        using var scenario = new WriteScenario();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Send = async request =>
        {
            var receipt = scenario.Apply(request);
            if (lookup)
            {
                throw new TimeoutException();
            }

            entered.SetResult();
            await release.Task;
            return receipt;
        };
        var definition = new AgentDefinition("write", "1", scenario.Limits, this, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)],
            new ScriptedModel(_ => new WriteTool("save", "A")));
        var store = directory.Open();
        var host = new AgentKernel(definition, Actor, store);
        var worker = new AgentKernel(definition, Actor, new AfterCommitStore(store, async entry =>
        {
            if (entry.Kind == RunEventKind.LookupReserved)
            {
                entered.SetResult();
                await release.Task;
            }
        }));
        var start = await host.StartAsync(Id, "save", "1");
        Task running = worker.RunAsync(Id, start.Version);
        if (lookup)
        {
            await running;
            var waiting = await host.GetReconciliationAsync(Id, Reviewer);
            running = worker.ReconcileAsAsync(Id, Reviewer, waiting);
        }

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var claim = await host.GetAsync(Id);
            var controlled = cancel ? await host.CancelAsync(Id, claim.Version) : await host.PauseAsync(Id, claim.Version);
            canRun = false;
            var ticket = await host.GetWriteRecoveryAsync(Id, Reviewer);
            Assert.Equal(controlled.Version, ticket.Version);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                host.GetWriteRecoveryAsync(Id, Reviewer with
                {
                    TenantId = "other"
                }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                host.GetWriteRecoveryAsync(Id, Reviewer with
                {
                    SubjectId = "inspector"
                }));
            stopped = ticket;
            foreach (var other in new[]
            {
                ticket with
                {
                    ExecutionId = Guid.NewGuid()
                }, ticket with
                {
                    Version = claim.Version
                },
                ticket with
                {
                    OperationId = Guid.NewGuid()
                }, ticket with
                {
                    RunId = Guid.NewGuid()
                }
            })
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => host.RecoverWriteAsync(Id, Reviewer, other));
            }

            var recovered = await host.RecoverWriteAsync(Id, Reviewer, ticket);
            Assert.Equal(RunStatus.NeedsReconciliation, recovered.Status);
            var result = await host.ReconcileAsAsync(Id, Reviewer, recovered);
            Assert.Equal(cancel ? RunStatus.Cancelled : RunStatus.Paused, result.Status);
            canRun = true;
            release.TrySetResult();
            await running;
            var actual = await host.GetAsync(Id);
            Assert.Equal(result.Version, actual.Version);
            Assert.Equal(result.Status, actual.Status);
            Assert.Equal(claim.Usage, actual.Usage);
            var effect = Assert.Single(actual.Steps.OfType<WriteObservation>());
            Assert.Equal(ticket.OperationId, effect.OperationId);
            Assert.Single(scenario.Records);
            Assert.Single(scenario.Sends);
            Assert.Single(scenario.Checks);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Theory]
    [InlineData(true, "inspect")]
    [InlineData(true, "review")]
    [InlineData(false, "run")]
    [InlineData(false, "review")]
    public async Task RevocationWhileLoadingTheInputPreventsManualConfirmation(bool delegated, string revoke)
    {
        using var directory = new TestDirectory();
        using var scenario = new WriteScenario();
        scenario.Send = request =>
        {
            scenario.Apply(request);
            throw new TimeoutException();
        };
        var duringReview = false;
        var definition = new AgentDefinition("write", "1", scenario.Limits, this, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)],
            new ScriptedModel(_ => new WriteTool("save", "A")), resultReview: this)
        {
            LoadInput = async (_, _, _) =>
            {
                await Task.Yield();
                if (duringReview)
                {
                    canInspect = revoke != "inspect";
                    canReview = revoke != "review";
                    canRun = revoke != "run";
                }

                return "text";
            }
        };
        var store = directory.Open();
        var host = new AgentKernel(definition, Actor, store);
        var start = await host.StartWithInputAsync(Id, "save", AgentInputReference.Create("doc", "1", "text"));
        var pending = await host.RunAsync(Id, start.Version);
        var ticket = await host.GetReconciliationAsync(Id, Reviewer);
        var request = Assert.Single(scenario.Sends);
        var receipt = Receipt(request, WriteOutcome.Confirmed, "saved-A");
        duringReview = true;
        if (delegated)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                host.ResolveAsAsync(Id, Reviewer, ticket, receipt, "case-1"));
        }
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                host.ResolveAsync(Id, pending.Version, Reviewer, receipt, "case-1"));
        }

        var events = await store.ReadEventsAsync(request.Scope, long.MaxValue, default);
        Assert.DoesNotContain(events, e => e.Kind == RunEventKind.Reviewed);
        duringReview = false;
        canInspect = canReview = true;
        var resolved = await host.ResolveAsAsync(Id, Reviewer, ticket, receipt, "case-2");
        Assert.Equal(pending.Version + 1, resolved.Version);
        Assert.Equal(RunStatus.Running, resolved.Status);
        Assert.Single(scenario.Records);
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
