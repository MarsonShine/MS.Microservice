using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class ClaimFailureTests
{
    private static readonly AgentLimits Limits = new(6, 3, 3, 2, TimeSpan.FromMinutes(1));

    [Fact]
    public async Task AReviewThatFinishesAfterTheDeadlineCannotAcceptAnAnswer()
    {
        var clock = new ManualClock();
        var script = new ScriptedModel(context => context.Observations.IsEmpty
            ? new ReadTool("get", "item")
            : new SubmitAnswer("12", [2]));
        var tool = new LookupTool("get", _ => "12");
        var definition = new AgentDefinition("test", "1", Limits, new TestAccess(), new LateReview(clock),
            [new QueryTool(new ToolContract("get", "1", "read", _ => true, _ => true), tool)], script);

        var result = await new ReadOnlyAgent(definition, Actor, clock).RunAsync("item");

        Assert.Equal(AgentStopReason.DeadlineReached, result.StopReason);
        Assert.Null(result.Answer);
        Assert.Equal(2, result.Steps.Length);
        Assert.Single(tool.Queries);
    }

    private sealed class LateReview(ManualClock clock) : IGoalVerifier
    {
        public GoalVerification Verify(AgentContext context, SubmitAnswer candidate)
        {
            clock.Advance(Limits.Timeout);
            return new GoalVerification(GoalVerdict.Accepted);
        }
    }

    [Theory]
    [InlineData("script", "default")]
    [InlineData("script", "empty")]
    [InlineData("script", "unknown")]
    [InlineData("model", "default")]
    [InlineData("model", "empty")]
    [InlineData("model", "unknown")]
    [InlineData("required", "default")]
    [InlineData("required", "empty")]
    [InlineData("required", "unknown")]
    public async Task InvalidProposalsHaveTheSameOutcomeAcrossEntrypoints(string source, string problem)
    {
        using var directory = new TestDirectory();
        AgentProposal Invalid(AgentContext _) => problem switch
        {
            "unknown" => new UnknownProposal("private"),
            "default" => new SubmitAnswer("answer", default),
            _ => new SubmitAnswer("answer", [])
        };
        var gateway = new RecordingGateway(Invalid);
        var definition = new AgentDefinition("test", "1", Limits, new TestAccess(), new StockVerifier(), [],
            script: source == "script" ? new ScriptedModel(Invalid) : null,
            model: source == "script" ? null : gateway, requiredStep: source == "required" ? Invalid : null);
        var memory = await new ReadOnlyAgent(definition, Actor).RunAsync("item");
        var kernel = new AgentWorkflowHost(definition, Actor, directory.Open());
        var start = await kernel.StartAsync(Id, "item", "1");
        var result = await kernel.RunAsync(Id, start.Version);
        var replay = await kernel.ReplayAsync(Id);
        Assert.Equal(problem == "unknown" ? AgentStopReason.InvalidProposal : AgentStopReason.NoProgress, result.Reason);
        Assert.Equal(memory.StopReason, result.Reason);
        Assert.Equal(memory.Usage, result.Usage);
        Assert.Equal(0, result.Usage.ToolCalls);
        Assert.Equal(source == "model" ? 2 * result.Usage.Requests : 0, gateway.Inputs.Count);
        Assert.Null(result.ExecutionId);
        Assert.Null(replay.Snapshot.Answer);
        Assert.Equal(result.Version, replay.Snapshot.Version);
        Assert.DoesNotContain("private", System.Text.Json.JsonSerializer.Serialize(replay));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeadlineWinsWhenTheHandlerWrapsCancellationInAnIoError(bool durable)
    {
        using var directory = new TestDirectory();
        var clock = new TriggerClock();
        var query = new LookupTool("get", _ =>
        {
            clock.Expire();
            throw new IOException("closed");
        });
        var definition = new AgentDefinition("test", "1", Limits, new TestAccess(), new StockVerifier(),
            [new QueryTool(new ToolContract("get", "1", "read", _ => true, _ => true), query)],
            new ScriptedModel(_ => new ReadTool("get", "item")));
        if (durable)
        {
            var kernel = new AgentWorkflowHost(definition, Actor, directory.Open(), clock);
            var start = await kernel.StartAsync(Id, "item", "1");
            var done = await kernel.RunAsync(Id, start.Version);
            Assert.Equal(AgentStopReason.DeadlineReached, done.Reason);
            Assert.Null(done.ExecutionId);
            Assert.Empty(done.Steps.OfType<ToolObservation>());
        }
        else
        {
            var done = await new ReadOnlyAgent(definition, Actor, clock).RunAsync("item");
            Assert.Equal(AgentStopReason.DeadlineReached, done.StopReason);
        }

        Assert.Single(query.Queries);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("catalog")]
    [InlineData("write")]
    public async Task AuthorizationOutageAfterClaimDoesNotLeaveTheRunExecuting(string boundary)
    {
        using var directory = new TestDirectory();
        using var scenario = new WriteScenario();
        var policy = new FailingAccess();
        var gateway = new RecordingGateway(_ => new WriteTool("save", "A"));
        var definition = new AgentDefinition("write", "1", Limits, policy, scenario,
            [new SafeWriteTool(Contract, scenario, scenario.Policy)], model: gateway);
        var when = boundary == "write" ? RunEventKind.WriteReserved : RunEventKind.Reserved;
        var store = new AfterCommitStore(directory.Open(), entry =>
        {
            if (entry.Kind == when)
            {
                policy.Failure = boundary;
            }

            return Task.CompletedTask;
        });
        var kernel = new AgentWorkflowHost(definition, Actor, store);
        var start = await kernel.StartAsync(Id, "save", "1");
        var result = await kernel.RunAsync(Id, start.Version);
        Assert.Equal(AgentStopReason.AuthorizationFailed, result.Reason);
        Assert.Null(result.ExecutionId);
        Assert.Empty(scenario.Sends);
        Assert.Equal(0, result.Usage.ToolCalls);
        Assert.Equal(boundary == "write" ? 1 : 0, gateway.Inputs.Count);
        Assert.Equal(gateway.Inputs.Count, result.Usage.Requests);
        policy.Failure = null;
        Assert.Equal(result.Version, (await kernel.GetAsync(Id)).Version);
    }

    [Fact]
    public async Task MissingCommitAcknowledgementRetainsTheClaimForRecovery()
    {
        using var directory = new TestDirectory();
        var store = directory.Open();
        var script = new ScriptedModel(_ => new RequestHelp("help"));
        var definition = new AgentDefinition("test", "1", Limits, new TestAccess(), new StockVerifier(), [], script);
        var worker = new AgentWorkflowHost(definition, Actor, new AfterCommitStore(store, entry =>
            entry.Kind == RunEventKind.Reserved ? throw new IOException("lost") : Task.CompletedTask));
        var start = await worker.StartAsync(Id, "item", "1");
        await Assert.ThrowsAsync<IOException>(() => worker.RunAsync(Id, start.Version));
        var claim = await new AgentWorkflowHost(definition, Actor, store).GetAsync(Id);
        Assert.Equal(RunStatus.Executing, claim.Status);
        Assert.NotNull(claim.ExecutionId);
        Assert.Empty(script.Calls);
    }

    [Fact]
    public async Task FailedReceiptCommitNeverReissuesTheWrite()
    {
        using var directory = new TestDirectory();
        using var scenario = new WriteScenario();
        var definition = scenario.Definition();
        var store = directory.Open();
        var worker = new AgentWorkflowHost(definition, Actor, new FailReceiptStore(store));
        var start = await worker.StartAsync(Id, "save", "1");
        await Assert.ThrowsAsync<IOException>(() => worker.RunAsync(Id, start.Version));
        var host = new AgentWorkflowHost(definition, Actor, store);
        var claim = await host.GetAsync(Id);
        Assert.Equal(RunStatus.Executing, claim.Status);
        Assert.Null(claim.Answer);
        var pending = await host.RecoverAsync(Id, claim.Version, claim.ExecutionId!.Value);
        var request = Assert.Single(scenario.Sends);
        var result = await host.ReconcileAsync(Id, pending.Version, request.OperationId);
        Assert.Equal(WriteStatus.Confirmed, Assert.Single(result.Actions).Status);
        Assert.Equal(request, Assert.Single(scenario.Checks));
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Records);
    }

    private sealed class FailReceiptStore(IRunStore store) : IRunStore
    {
        public ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token) => store.ReadAsync(key, token);

        public ValueTask<System.Collections.Immutable.ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key,
            long throughVersion, CancellationToken token) => store.ReadEventsAsync(key, throughVersion, token);

        public ValueTask<bool> TryCommitAsync(RunKey key, long version, StoredRun next, RunEvent entry,
            CancellationToken token) => entry.Kind == RunEventKind.WriteRecorded
            ? throw new IOException("commit failed")
            : store.TryCommitAsync(key, version, next, entry, token);
    }

    private sealed record UnknownProposal(string Content) : AgentProposal;

    private sealed class FailingAccess : IAgentAuthorization
    {
        public string? Failure
        {
            get; set;
        }

        public bool CanRun(AgentIdentity actor, string domain) =>
            Failure == "run" ? throw new IOException("run permissions") : true;

        public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) =>
            Failure is "catalog" or "write" ? throw new IOException("tool permissions") : true;
    }

    private sealed class TriggerClock : TimeProvider
    {
        private Action? deadline;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                deadline = () => callback(state);
            }

            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }

        internal void Expire() => deadline!.Invoke();
    }
}
