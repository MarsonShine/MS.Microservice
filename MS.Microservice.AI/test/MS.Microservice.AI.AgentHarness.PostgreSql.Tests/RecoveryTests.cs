using MS.Microservice.AI.AgentHarness.Abstractions;
using Npgsql;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.PostgreSql.Tests;

internal sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AGENT_HARNESS_TEST_POSTGRES")))
        {
            Skip = "请先显式迁移隔离的测试库，并设置 AGENT_HARNESS_TEST_POSTGRES。";
        }
    }

    internal static NpgsqlDataSource Open() =>
        NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("AGENT_HARNESS_TEST_POSTGRES")!);
}

public sealed class RecoveryTests
{

    private static readonly AgentIdentity Actor = new("tenant", "subject", "agent");
    private static string NewId() => Guid.NewGuid().ToString("N");

    [DatabaseFact]
    public async Task WorkflowVersionChangePreventsResumeAfterPause()
    {
        await using var db = DatabaseFactAttribute.Open();
        var id = NewId();
        var probe = new Probe();
        var start = await probe.Open(db).StartAsync(id, "goal", "1");
        var paused = await probe.Open(db).PauseAsync(id, start.Version);
        Assert.Equal(RunStatus.Paused, (await probe.Open(db).GetAsync(id)).Status);
        await using var command = db.CreateCommand("""
            UPDATE agent_harness.runs SET workflow_version = 'different' WHERE run_key = $1
            """);
        var key = new RunKey("probe", Actor, id);
        command.Parameters.AddWithValue(key.StorageId());
        Assert.Equal(1, await command.ExecuteNonQueryAsync());

        await Assert.ThrowsAsync<InvalidDataException>(() => probe.Open(db).ResumeAsync(id, paused.Version));
        Assert.Equal(paused.Version, (await new PostgresRunStore(db).ReadAsync(key, default))!.Version);
        Assert.Equal(0, probe.Calls);
    }

    [DatabaseFact]
    public async Task ForcedExitKeepsTheReservedBudget()
    {
        await using var db = DatabaseFactAttribute.Open();
        var scenario = new Probe();
        var kernel = scenario.Open(db, maxRequests: 1);
        if (Environment.GetEnvironmentVariable(CrashProcess.ChildKey) is { } childId)
        {
            // 只在父测试启动的独立测试宿主中模拟突然退出。此时请求已经登记，还没有返回用量。
            var run = await kernel.GetAsync(childId);
            scenario.OnSend = () =>
            {
                Environment.Exit(87);
                return Task.CompletedTask;
            };
            await kernel.StepAsync(childId, run.Version);
            return;
        }

        var id = NewId();
        var initial = await kernel.StartAsync(id, "private-input", "v1");
        await CrashProcess.RunAsync(id, nameof(ForcedExitKeepsTheReservedBudget));
        var restarted = scenario.Open(db, maxRequests: 1);
        var claimed = await restarted.GetAsync(id);
        Assert.Equal(RunStatus.Executing, claimed.Status);
        Assert.Equal(initial.Deadline, claimed.Deadline);
        Assert.Equal(1, claimed.Usage.Requests);
        Assert.Equal(0, claimed.Usage.SentRequests);
        Assert.Equal(1, claimed.Usage.ReservedRequests);
        Assert.Equal(1, claimed.Usage.UnreportedRequests);
        Assert.Equal(1m, claimed.Usage.Cost);
        var recovered = await restarted.RecoverAsync(id, claimed.Version, claimed.ExecutionId!.Value);
        var stopped = await restarted.RunAsync(id, recovered.Version);
        Assert.Equal(AgentStopReason.RequestLimitReached, stopped.Reason);
        Assert.Equal(0, scenario.Calls);
        var replay = await restarted.ReplayAsync(id);
        Assert.Equal([RunEventKind.Started, RunEventKind.Reserved, RunEventKind.Interrupted, RunEventKind.Stopped],
            replay.Events.Select(e => e.Kind));
        Assert.Equal(0, scenario.Calls);
    }

    [DatabaseFact]
    public async Task ConcurrentStartsAndClaimsHaveOneWinnerAndLateRepliesCannotReplaceItsSuccessor()
    {
        await using var db = DatabaseFactAttribute.Open();
        var id = NewId();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new Probe
        {
            OnSend = () =>
            {
                entered.TrySetResult();
                return release.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        };
        var fast = new Probe();
        var starts = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            slow.Open(db).StartAsync(id, "goal", "1")));
        Assert.Single(starts.Select(s => s.RunId).Distinct());
        var workers = Enumerable.Range(0, 6).Select(_ => slow.Open(db).StepAsync(id, starts[0].Version)).ToArray();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var next = fast.Open(db);
        var claimed = await next.GetAsync(id);
        Assert.Equal(RunStatus.Executing, claimed.Status);
        Assert.Equal(1, slow.Calls);
        var released = await next.RecoverAsync(id, claimed.Version, claimed.ExecutionId!.Value);
        var final = await next.RunAsync(id, released.Version);
        release.SetResult();
        await Task.WhenAll(workers);
        var replay = await next.ReplayAsync(id);

        Assert.Equal(1, slow.Calls);
        Assert.Equal(1, fast.Calls);
        Assert.Equal(2, replay.Snapshot.Usage.Requests);
        Assert.Equal(1, replay.Snapshot.Usage.UnreportedRequests);
        Assert.Equal(AgentStopReason.HelpRequested, replay.Snapshot.Reason);
        Assert.Equal(final.Version, replay.Snapshot.Version);
        Assert.Equal([1L, 2L, 3L, 4L, 5L], replay.Events.Select(e => e.Version));
        Assert.NotEqual(replay.Events[1].ExecutionId, replay.Events[^1].ExecutionId);
        Assert.Single(replay.Events, e => e.Kind == RunEventKind.Recorded);
    }

    [DatabaseFact]
    public async Task RejectedEventInsertRollsBackClaimAndLeavesToolUncalled()
    {
        await using var db = DatabaseFactAttribute.Open();
        var id = NewId();
        var probe = new Probe();
        var kernel = probe.Open(db);
        var start = await kernel.StartAsync(id, "goal", "1");
        // 在专用测试运行中占用下一事件版本，模拟保存事件失败，观察同一事务中的快照能否回滚。
        await using var command = db.CreateCommand("""
            INSERT INTO agent_harness.events(run_key, version, summary) VALUES ($1, 2, '{}')
            """);
        command.Parameters.AddWithValue(new RunKey("probe", Actor, id).StorageId());
        await command.ExecuteNonQueryAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => kernel.StepAsync(id, start.Version));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
        var untouched = await kernel.GetAsync(id);
        Assert.Equal(start.Version, untouched.Version);
        Assert.Equal(0, untouched.Usage.Requests);
        Assert.Equal(0, probe.Calls);
        Assert.Single((await kernel.ReplayAsync(id)).Events);
    }


    private sealed class Probe : IAgentAuthorization, IGoalVerifier, IModelGateway
    {
        private int calls;
        public int Calls => calls;
        public string Route => "probe/v1";
        public decimal? MaxRequestCost => 1;
        public Func<Task> OnSend { get; set; } = () => Task.CompletedTask;

        public AgentWorkflowHost Open(NpgsqlDataSource db, int maxRequests = 3)
        {
            var limits = new AgentLimits(8, 3, maxRequests, 0, TimeSpan.FromMinutes(5), 3);
            return new AgentWorkflowHost(new AgentDefinition("probe", "1", limits, this, this, [], model: this),
                Actor, new PostgresRunStore(db));
        }

        public async ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            await OnSend();
            return new ModelReply(new RequestHelp("缺少资料"), Tokens: 2, Cost: 0.1m);
        }

        public bool CanRun(AgentIdentity actor, string domain) => actor == Actor;
        public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => false;
        public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) => throw new InvalidOperationException();
    }
}
