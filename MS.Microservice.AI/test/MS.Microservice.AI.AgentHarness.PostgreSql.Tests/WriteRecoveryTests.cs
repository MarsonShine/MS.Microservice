using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.PostgreSql.Tests;

public sealed class WriteRecoveryTests
{
    private static readonly AgentIdentity Actor = new("tenant", "buyer", "agent");

    [DatabaseFact]
    public async Task CrashBoundariesDoNotRepeatAnExternalEffect()
    {
        await using var db = DatabaseFactAttribute.Open();
        if (Environment.GetEnvironmentVariable(CrashProcess.ChildKey) is { } key)
        {
            var parts = key.Split('-');
            Assert.Equal(2, parts.Length);
            Assert.Contains(parts[0], new[] { "intent", "external", "local" });
            Assert.True(Guid.TryParseExact(parts[1], "N", out _));
            var child = new Provider(key);
            var worker = child.Open(new CrashStore(new PostgresRunStore(db), parts[0]));
            var start = await worker.GetAsync(key);
            await worker.RunAsync(key, start.Version);
            return;
        }

        foreach (var point in new[] { "intent", "external", "local" })
        {
            var id = point + "-" + Guid.NewGuid().ToString("N");
            var provider = new Provider(id);
            try
            {
                var host = provider.Open(new PostgresRunStore(db));
                var initial = await host.StartAsync(id, "save", "1");
                await CrashProcess.RunAsync(id, nameof(CrashBoundariesDoNotRepeatAnExternalEffect));
                var state = await host.GetAsync(id);
                Assert.Equal(initial.RunId, state.RunId);
                var action = Assert.Single(state.Actions);
                Assert.Equal(point == "intent" ? 0 : 1, provider.Calls());
                switch (point)
                {
                    case "intent":
                        Assert.Equal(WriteStatus.Ready, action.Status);
                        Assert.Equal(0, state.Usage.ToolCalls);
                        break;
                    case "external":
                        Assert.Equal(WriteStatus.Sending, action.Status);
                        state = await host.RecoverAsync(id, state.Version, state.ExecutionId!.Value);
                        Assert.Equal(RunStatus.NeedsReconciliation, state.Status);
                        Assert.Equal(state.Version, (await host.RunAsync(id, state.Version)).Version);
                        state = await host.ReconcileAsync(id, state.Version, action.Request.OperationId);
                        Assert.Equal(1, provider.Lookups);
                        break;
                    case "local":
                        Assert.Equal(WriteStatus.Confirmed, action.Status);
                        Assert.Equal(0, provider.Lookups);
                        break;
                }

                var final = await host.RunAsync(id, state.Version);
                Assert.Equal(RunStatus.Succeeded, final.Status);
                Assert.Equal(1, final.Usage.ToolCalls);
                Assert.Equal(action.Request, Assert.Single(final.Actions).Request);
                var replay = await host.ReplayAsync(id);
                Assert.Single(replay.Events, e => e.Kind == RunEventKind.WriteReserved);
                Assert.Single(replay.Snapshot.Steps.OfType<WriteObservation>());
                Assert.Equal(1, provider.Calls());
                Assert.Equal(action.Request.Digest(), File.ReadAllText(provider.FilePath).Trim());
            }
            finally
            {
                File.Delete(provider.FilePath);
            }
        }
    }

    private sealed class CrashStore(IRunStore inner, string point) : IRunStore
    {
        public ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token) => inner.ReadAsync(key, token);

        public ValueTask<ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key, long version, CancellationToken token) =>
            inner.ReadEventsAsync(key, version, token);

        public async ValueTask<bool> TryCommitAsync(RunKey key, long version, StoredRun row,
            RunEvent entry, CancellationToken token)
        {
            if ((entry.Kind == RunEventKind.WriteReserved && point == "intent") ||
                (entry.Kind == RunEventKind.WriteRecorded && point == "external"))
            {
                Environment.Exit(87);
            }

            var saved = await inner.TryCommitAsync(key, version, row, entry, token);
            if (saved && entry.Kind == RunEventKind.WriteRecorded && point == "local")
            {
                Environment.Exit(87);
            }

            return saved;
        }
    }

    private sealed class Provider(string id) : IAgentAuthorization, IGoalVerifier, IDecisionSource, IWriteHandler
    {
        internal string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, id + ".effect");
        internal int Lookups
        {
            get; private set;
        }
        internal int Calls() => File.Exists(FilePath) ? File.ReadAllLines(FilePath).Length : 0;

        internal AgentKernel Open(IRunStore store)
        {
            var tool = new SafeWriteTool(new ToolContract("save", "1", "保存", arg => arg == "A", v => v == "ok"),
                this, new WritePolicy(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromSeconds(10)));
            var limits = new AgentLimits(5, 3, 0, 2, TimeSpan.FromMinutes(5));
            return new AgentKernel(new AgentDefinition("crash", "1", limits, this, this, [tool], this), Actor, store);
        }

        public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<AgentProposal>(context.Writes.Count == 0
                ? new WriteTool("save", "A") : new SubmitAnswer("ok", [context.Writes[0].Number]));

        public WritePlan Prepare(AgentContext context, string argument) => new("draft", "A", "v1", argument, "保存 A");

        public async ValueTask<WriteReceipt> ExecuteAsync(WriteRequest request, CancellationToken token)
        {
            // 每次调用都追加一行。即使键相同，也能直接看出内核有没有多发一次请求。
            await File.AppendAllTextAsync(FilePath, request.Digest() + Environment.NewLine, token);
            return new WriteReceipt(request.OperationId, request.Digest(), WriteOutcome.Confirmed, "ok");
        }

        public async ValueTask<WriteReceipt> LookupAsync(WriteRequest request, CancellationToken token)
        {
            Lookups++;
            var recorded = (await File.ReadAllTextAsync(FilePath, token)).Trim();
            return new WriteReceipt(request.OperationId, recorded, WriteOutcome.Confirmed, "ok");
        }

        public bool Matches(WriteRequest request, string value) => value == "ok";
        public bool CanRun(AgentIdentity actor, string domain) => actor == Actor;
        public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => actor == Actor && tool == "save";
        public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
            new(context.Writes is [{ Value: "ok" }] ? GoalVerdict.Accepted : GoalVerdict.Rejected);
    }
}
