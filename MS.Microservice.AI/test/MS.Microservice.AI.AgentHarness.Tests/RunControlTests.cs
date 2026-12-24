using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.AI.AgentHarness.Adapters;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.Tests;

internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset time = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => time;
    internal void Advance(TimeSpan duration) => time += duration;
}

internal sealed class TestDirectory : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "test-runs", Guid.NewGuid().ToString("N")));

    internal string SnapshotPath(RunKey key) => Path.Combine(directory.FullName, key.StorageId() + ".json");
    internal IRunStore Open() => new LocalRunStore(directory.FullName);
    internal IRunStore Open(Action<string, string> replace) => new LocalRunStore(directory.FullName, replace);

    public void Dispose() => directory.Delete(recursive: true);
}

internal sealed class TestAccess : IAgentAuthorization
{
    internal bool Enabled { get; set; } = true;
    internal bool ToolsEnabled { get; set; } = true;
    public bool CanRun(AgentIdentity actor, string domain) => Enabled;
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => ToolsEnabled;
}

public sealed class RunControlTests : IDisposable
{
    private const string Id = "order/../1";
    private const string Goal = "private-part";
    private readonly TestDirectory directory = new();
    private readonly ManualClock clock = new();
    private readonly TestAccess access = new();
    private readonly LookupTool tool = new("get", _ => "private-answer");
    private readonly StockVerifier verifier = new();
    private readonly ScriptedModel model = new(context => context.Observations.Count == 0
        ? new ReadTool("get", context.Goal) : new SubmitAnswer(context.Observations[^1].Value!, [2]));
    private static readonly AgentIdentity Actor = new("tenant", "person", "agent");

    private AgentWorkflowHost Open(string version = "1", string toolVersion = "1", AgentIdentity? actor = null,
        string domain = "test", int maxSteps = 6, IDecisionSource? script = null)
    {
        var contract = new ToolContract("get", toolVersion, "查询", input => input == Goal, _ => true);
        var definition = new AgentDefinition(domain, version, new AgentLimits(maxSteps, 3, 0, 2, TimeSpan.FromMinutes(1)),
            access, verifier, [new QueryTool(contract, tool)], script ?? model);
        return new AgentWorkflowHost(definition, actor ?? Actor, directory.Open(), clock, TimeSpan.FromHours(1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other-workflow")]
    public async Task MissingOrDifferentWorkflowVersionCannotAdvance(string? definition)
    {
        var start = await Open().StartAsync(Id, Goal, "1");
        var key = new RunKey("test", Actor, Id);
        var path = directory.SnapshotPath(key);
        var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        file["State"]!["WorkflowVersion"] = definition;
        await File.WriteAllTextAsync(path, file.ToJsonString());

        await Assert.ThrowsAsync<InvalidDataException>(() => Open().RunAsync(Id, start.Version));
        Assert.Single(await directory.Open().ReadEventsAsync(key, long.MaxValue, default));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalReadersWaitForTheSameRunLockAndObserveCancellation(bool events)
    {
        var start = await Open().StartAsync(Id, Goal, "1");
        var store = directory.Open();
        var key = new RunKey("test", Actor, Id);
        var path = directory.SnapshotPath(key);

        async Task<long> ReadVersionAsync(CancellationToken token)
        {
            return events ? Assert.Single(await store.ReadEventsAsync(key, start.Version, token)).Version
                : (await store.ReadAsync(key, token))!.Version;
        }

        Task<long> pending;
        using (File.Open(path + ".lock", FileMode.Open, FileAccess.Write, FileShare.None))
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // 模拟另一进程正在替换快照。此时读取应等待锁释放，直接打开文件就会抛出 IOException。
            using var source = new CancellationTokenSource();
            var cancelled = ReadVersionAsync(source.Token);
            source.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            pending = ReadVersionAsync(default);
            Assert.False(pending.IsCompleted);
            Assert.Equal(1, (await Open().StartAsync("independent", Goal, "1")).Version);
        }

        Assert.Equal(start.Version, await pending);
    }

    [Fact]
    public async Task ReplacingASnapshotPreservesTheVersionHeldByAnExistingReader()
    {
        var host = Open();
        var start = await host.StartAsync(Id, Goal, "1");
        var key = new RunKey("test", Actor, Id);
        // 旧版进程读文件时不会申请运行锁。让它保持文件打开，检查替换后新旧进程能否各自读到完整的一版。
        await using var reader = File.Open(directory.SnapshotPath(key), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        var paused = await host.PauseAsync(Id, start.Version);
        using var previous = await JsonDocument.ParseAsync(reader);
        Assert.Equal(start.Version, previous.RootElement.GetProperty("State").GetProperty("Version").GetInt64());
        var replay = await Open().ReplayAsync(Id);
        Assert.Equal(start.Version + 1, paused.Version);
        Assert.Equal(RunStatus.Paused, replay.Snapshot.Status);
        Assert.Equal(paused.Version, replay.Snapshot.Version);
        Assert.Equal(paused.Version, replay.Events[^1].Version);
    }

    [Fact]
    public async Task StepRestartPauseResumeAndReplayShareOneTimeline()
    {
        var start = await Open().StartAsync(Id, Goal, "input");
        var duplicate = await Open().StartAsync(Id, Goal, "input");
        Assert.Equal(start.RunId, duplicate.RunId);
        Assert.Equal(start.Version, duplicate.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open().StartAsync(Id, "other", "input"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Open().StartAsync(Id, Goal, "other"));

        var proposed = await Open().StepAsync(Id, start.Version);
        Assert.Single(model.Calls);
        Assert.Empty(tool.Queries);
        Assert.Equal(proposed.Version, (await Open().RunAsync(Id, start.Version)).Version);
        var paused = await Open().PauseAsync(Id, proposed.Version);
        Assert.Equal(RunStatus.Paused, (await Open().RunAsync(Id, paused.Version)).Status);
        Assert.Empty(tool.Queries);
        var resumed = await Open().ResumeAsync(Id, paused.Version);
        var observed = await Open().StepAsync(Id, resumed.Version);
        Assert.Single(tool.Queries);
        Assert.Single(model.Calls);
        var end = await Open().RunAsync(Id, observed.Version);

        Assert.Equal("private-answer", end.Answer?.Answer);
        Assert.Equal(start.Deadline, end.Deadline);
        Assert.Equal(2, end.Usage.Decisions);
        Assert.Equal(1, end.Usage.ToolCalls);
        Assert.Equal(end.Version, (await Open().CancelAsync(Id, end.Version)).Version);
        Assert.Equal(end.Version, (await Open().RunAsync(Id, end.Version)).Version);
        var replay = await Open().ReplayAsync(Id);
        Assert.Equal("private-answer", replay.Snapshot.Answer?.Answer);
        Assert.Equal([RunEventKind.Started, RunEventKind.Reserved, RunEventKind.Recorded,
            RunEventKind.PauseRequested, RunEventKind.Resumed, RunEventKind.Reserved, RunEventKind.Recorded,
            RunEventKind.Reserved, RunEventKind.Recorded], replay.Events.Select(e => e.Kind));
        Assert.Equal(2, Assert.Single(replay.Events[^1].Evidence));
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(replay.Events));
        Assert.Equal(2, model.Calls.Count);
        Assert.Single(tool.Queries);
        Assert.Equal(1, verifier.Calls);

        clock.Advance(TimeSpan.FromHours(2));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Open().GetAsync(Id));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Open().StartAsync(Id, Goal, "input"));
    }

    [Fact]
    public async Task RestartCannotResetDeadlineOrChangeRulesOrLimits()
    {
        var start = await Open().StartAsync(Id, Goal, "v");
        foreach (var kernel in new[] { Open(version: "2"), Open(toolVersion: "2"), Open(maxSteps: 9) })
        {
            var blocked = await kernel.RunAsync(Id, start.Version);
            Assert.Equal(RunStatus.Incompatible, blocked.Status);
            Assert.Equal(start.Version, blocked.Version);
        }

        var pause = await Open().PauseAsync(Id, start.Version);
        clock.Advance(TimeSpan.FromMinutes(1));
        var end = await Open().ResumeAsync(Id, pause.Version);
        Assert.Equal(AgentStopReason.DeadlineReached, end.Reason);
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task RequestsAndEventsAreScopedToTheWholeIdentity()
    {
        await Open().StartAsync(Id, Goal, "v");
        foreach (var kernel in new[]
        {
            Open(domain: "other"),
            Open(actor: Actor with { TenantId = "other" }),
            Open(actor: Actor with { SubjectId = "other" }),
            Open(actor: Actor with { AgentId = "other" })
        })
        {
            await Assert.ThrowsAsync<KeyNotFoundException>(() => kernel.ReplayAsync(Id));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => kernel.StepAsync(Id, 1));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => kernel.CancelAsync(Id, 1));
        }

        access.Enabled = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Open().GetAsync(Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Open().RunAsync(Id, 1));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Open().StartAsync("another", Goal, "v"));
    }

    [Fact]
    public async Task RevokeBeforeReadOrReplayPreventsAccess()
    {
        var start = await Open().StartAsync(Id, Goal, "v");
        var proposed = await Open().StepAsync(Id, start.Version);
        access.ToolsEnabled = false;
        Assert.Equal(AgentStopReason.AccessDenied, (await Open().RunAsync(Id, proposed.Version)).Reason);
        Assert.Empty(tool.Queries);

        access.ToolsEnabled = true;
        var other = await Open().StartAsync("other", Goal, "v");
        await Open().RunAsync("other", other.Version);
        access.ToolsEnabled = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Open().ReplayAsync("other"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Open().GetAsync("other"));
        access.ToolsEnabled = true;
        Assert.Equal(RunStatus.Succeeded, (await Open().GetAsync("other")).Status);
    }

    [Fact]
    public async Task CancelIsTerminalAndHostShutdownIsRecoverable()
    {
        var start = await Open().StartAsync(Id, Goal, "v");
        var cancelled = await Open().CancelAsync(Id, start.Version);
        Assert.Equal(RunStatus.Cancelled, (await Open().ResumeAsync(Id, cancelled.Version)).Status);
        Assert.Equal(AgentStopReason.Cancelled, (await Open().RunAsync(Id, cancelled.Version)).Reason);
        Assert.Empty(model.Calls);

        var other = await Open().StartAsync("live", Goal, "v");
        using var source = new CancellationTokenSource();
        var shutdown = new ScriptedModel(_ =>
        {
            source.Cancel();
            return new RequestHelp("host");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Open(script: shutdown).StepAsync("live", other.Version, source.Token));
        var claim = await Open().GetAsync("live");
        Assert.Equal(RunStatus.Executing, claim.Status);
        Assert.Equal(claim.Version, (await Open().RecoverAsync("live", claim.Version, Guid.NewGuid())).Version);
        var recovered = await Open().RecoverAsync("live", claim.Version, claim.ExecutionId!.Value);
        Assert.Equal(RunStatus.Succeeded, (await Open().RunAsync("live", recovered.Version)).Status);
    }

    [Fact]
    public async Task ReconstructedProgressStopsTheSameQueryAcrossRestarts()
    {
        var repeat = new ScriptedModel(_ => new ReadTool("get", Goal));
        var state = await Open(script: repeat).StartAsync(Id, Goal, "v");
        for (var i = 0; i < 4; i++)
        {
            state = await Open(script: repeat).StepAsync(Id, state.Version);
        }

        Assert.Equal(AgentStopReason.NoProgress, state.Reason);
        Assert.Equal(2, tool.Queries.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ControlDuringDecisionKeepsTheReplyButDoesNotIssueTheRead(bool cancel)
    {
        var decision = new WaitingDecision();
        var kernel = Open(script: decision);
        var start = await kernel.StartAsync(Id, Goal, "input");
        var running = kernel.RunAsync(Id, start.Version);
        await decision.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var claim = await Open().GetAsync(Id);
        var pending = cancel
            ? await Open().CancelAsync(Id, claim.Version)
            : await Open().PauseAsync(Id, claim.Version);
        Assert.Equal(RunStatus.Executing, pending.Status);
        Assert.Equal(cancel, pending.CancelRequested);
        Assert.Equal(!cancel, pending.PauseRequested);
        decision.Release.SetResult();
        var stopped = await running;
        Assert.Equal(cancel ? RunStatus.Cancelled : RunStatus.Paused, stopped.Status);
        Assert.Single(stopped.Steps);
        Assert.Empty(tool.Queries);
    }

    private sealed class WaitingDecision : IDecisionSource
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken)
        {
            Entered.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new ReadTool("get", context.Goal);
        }
    }

    public void Dispose() => directory.Dispose();
}
