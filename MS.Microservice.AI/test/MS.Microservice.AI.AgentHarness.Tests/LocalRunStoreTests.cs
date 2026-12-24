using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;
using static MS.Microservice.AI.AgentHarness.Tests.WriteScenario;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class LocalRunStoreTests : IApprovalGate, IDisposable
{
    private readonly TestDirectory directory = new();
    private readonly WriteScenario scenario = new();

    private static IOException WindowsError(int code) => new("ReplaceFile", unchecked((int)0x80070000) | code);

    private AgentWorkflowHost Open(Action<string, string> replace) =>
        new(scenario.Definition(), Actor, directory.Open(replace), scenario.Clock);

    [Theory]
    [InlineData(1175, 4)]
    [InlineData(1176, 1)]
    [InlineData(1177, 1)]
    [InlineData(32, 1)]
    [InlineData(5, 1)]
    public async Task FailedReplacementPreservesTheLastCommitAndReportsTheOriginalError(int code, int attempts)
    {
        var failure = WindowsError(code);
        var calls = 0;
        var kernel = Open((_, _) =>
        {
            calls++;
            throw failure;
        });
        var start = await kernel.StartAsync(Id, "save", "input");

        var error = await Assert.ThrowsAsync<IOException>(() => kernel.PauseAsync(Id, start.Version));

        Assert.Same(failure, error);
        Assert.Equal(attempts, calls);
        Assert.Equal(attempts, error.Data["ReplaceAttempts"]);
        Assert.Equal(start.Version + 1, error.Data["SnapshotVersion"]);
        var replay = await kernel.ReplayAsync(Id);
        Assert.Equal(start.Version, replay.Snapshot.Version);
        Assert.Equal(RunEventKind.Started, Assert.Single(replay.Events).Kind);
    }

    [Fact]
    public async Task ReaderWaitsForTheRetriedCommitAndSeesTheNewVersion()
    {
        var reader = directory.Open();
        var key = new RunKey("write", Actor, Id);
        Task<StoredRun?>? pending = null;
        var kernel = Open((temp, path) =>
        {
            if (pending is null)
            {
                pending = reader.ReadAsync(key, default).AsTask();
                throw WindowsError(1175);
            }

            Assert.False(pending.IsCompleted);
            File.Replace(temp, path, null);
        });
        var start = await kernel.StartAsync(Id, "save", "input");

        var paused = await kernel.PauseAsync(Id, start.Version);

        Assert.NotNull(pending);
        Assert.Equal(start.Version + 1, paused.Version);
        Assert.Equal(paused.Version, (await pending)!.Version);
    }

    [Fact]
    public async Task CancellationStopsReplacementAndReleasesTheLock()
    {
        using var source = new CancellationTokenSource();
        var calls = 0;
        var kernel = Open((_, _) =>
        {
            calls++;
            source.Cancel();
            throw WindowsError(1175);
        });
        var start = await kernel.StartAsync(Id, "save", "input");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            kernel.PauseAsync(Id, start.Version, source.Token));

        Assert.Equal(1, calls);
        var reopened = new AgentWorkflowHost(scenario.Definition(), Actor, directory.Open(), scenario.Clock);
        Assert.Equal(RunStatus.Paused, (await reopened.PauseAsync(Id, start.Version)).Status);
    }

    [Fact]
    public async Task RetryingApprovalAndReceiptDoesNotRepeatTheWriteOrAppendDuplicateEvents()
    {
        var failNext = false;
        var failures = 0;
        void Replace(string temp, string path)
        {
            if (failNext)
            {
                failNext = false;
                failures++;
                throw WindowsError(1175);
            }

            File.Replace(temp, path, null);
        }

        var tool = new ApprovalTool(Contract, scenario, scenario.Policy with
        {
            IdempotencyWindow = TimeSpan.Zero
        }, this, TimeSpan.FromMinutes(5));
        var kernel = new AgentWorkflowHost(scenario.Definition(tool), Actor, directory.Open(Replace), scenario.Clock);
        var start = await kernel.StartAsync(Id, "save", "input");
        await kernel.RunAsync(Id, start.Version);
        var preview = await kernel.GetApprovalAsync(Id, Reviewer);

        failNext = true;
        var approved = await kernel.DecideAsync(Id, Reviewer, preview, ApprovalChoice.Approve);
        scenario.Send = request =>
        {
            // 订单已经生效，下一次保存的是回执。即使替换失败，也不能再下单。
            var receipt = scenario.Apply(request);
            failNext = true;
            return ValueTask.FromResult(receipt);
        };
        var done = await kernel.RunAsync(Id, approved.Version);

        Assert.Equal(2, failures);
        Assert.Equal(RunStatus.Succeeded, done.Status);
        Assert.Single(scenario.Sends);
        Assert.Single(scenario.Records);
        var replay = await kernel.ReplayAsync(Id);
        Assert.Single(replay.Events, e => e.Kind == RunEventKind.ApprovalDecided);
        Assert.Single(replay.Events, e => e.Kind == RunEventKind.WriteRecorded);
        Assert.Equal(done.Version, replay.Events[^1].Version);
        Assert.Equal(done.Version, replay.Snapshot.Version);
    }

    public bool CanApprove(AgentIdentity reviewer, WriteRequest request) => reviewer == Reviewer;

    public ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token) =>
        ValueTask.FromResult(TargetVerdict.Current);

    public void Dispose()
    {
        directory.Dispose();
        scenario.Dispose();
    }
}
