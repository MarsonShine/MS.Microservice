using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;
using System.Transactions;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.PostgreSql.Tests;

public sealed class WriteRecoveryTests
{
    private static readonly AgentIdentity Actor = new("tenant", "buyer", "agent");

    [DatabaseFact]
    public async Task FailedDecisionPreservesCheckpointAndCancellationClearsIt()
    {
        await using var db = DatabaseFactAttribute.Open();
        var store = new PostgresRunStore(db);
        var id = Guid.NewGuid().ToString("N");
        var provider = new Provider(id);
        var manager = new AgentIdentity("tenant", "reviewer", "approval");
        var host = provider.Open(store, true);
        var start = await host.StartAsync(id, "private-goal", "1");
        await host.RunAsync(id, start.Version);
        var preview = await host.GetApprovalAsync(id, manager);
        var key = preview.Request.Scope;
        var pending = (await store.ReadAsync(key, default))!;
        Assert.NotNull(pending.Checkpoint);
        Assert.DoesNotContain("private-goal", pending.Checkpoint);

        await using var command = db.CreateCommand("""
            INSERT INTO agent_harness.events(run_key, version, summary) VALUES ($1, $2, '{}')
            """);
        command.Parameters.AddWithValue(key.StorageId());
        command.Parameters.AddWithValue(pending.Version + 1);
        await command.ExecuteNonQueryAsync();
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            host.DecideAsync(id, manager, preview, ApprovalChoice.Approve));
        Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal(pending, await store.ReadAsync(key, default));

        command.CommandText = "DELETE FROM agent_harness.events WHERE run_key = $1 AND version = $2";
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        var paused = await provider.Open(store, true).PauseAsync(id, pending.Version);
        Assert.Equal(pending.Checkpoint, (await store.ReadAsync(key, default))!.Checkpoint);
        var cancelled = await provider.Open(store, true).CancelAsync(id, paused.Version);
        Assert.Equal(RunStatus.Cancelled, cancelled.Status);
        Assert.Null((await store.ReadAsync(key, default))!.Checkpoint);
        Assert.Equal(RunStatus.Cancelled, (await provider.Open(store, true).RunAsync(id, cancelled.Version)).Status);
        Assert.Equal(0, provider.Calls());
    }

    [DatabaseFact]
    public async Task ApprovalAndManualReviewRemainAuditableAfterThePayloadExpires()
    {
        await using var db = DatabaseFactAttribute.Open();
        var store = new PostgresRunStore(db);
        var id = Guid.NewGuid().ToString("N");
        var provider = new Provider(id)
        {
            Clock = new OldClock(),
            LoseReceipt = true
        };
        var manager = new AgentIdentity("tenant", "reviewer", "approval");
        var reviewer = new AgentIdentity("tenant", "accountant", "desk");
        var host = provider.Open(store, true);
        try
        {
            var start = await host.StartAsync(id, "private-goal", "1");
            await host.RunAsync(id, start.Version);
            var preview = await host.GetApprovalAsync(id, manager);
            var approved = await host.DecideAsync(id, manager, preview, ApprovalChoice.Approve);
            var lost = await host.RunAsync(id, approved.Version);
            Assert.Equal(RunStatus.NeedsReconciliation, lost.Status);
            var receipt = new WriteReceipt(preview.Request.OperationId, preview.RequestDigest, WriteOutcome.Confirmed, "ok");
            var reviewed = await host.ResolveAsync(id, lost.Version, reviewer, receipt, "private-evidence");
            var done = await host.RunAsync(id, reviewed.Version);
            Assert.Equal(RunStatus.Succeeded, done.Status);
            var replay = await host.ReplayAsync(id);
            Assert.Equal(done.Version, replay.Snapshot.Version);
            Assert.All(replay.Events, entry => Assert.Null(entry.Audit));
            Assert.Equal(1, provider.Calls());

            var key = new RunKey("crash", Actor, id);
            Assert.NotNull(await store.ReadAsync(key, default));
            await new AgentDatabaseMigrator(db).PurgeExpiredAsync();
            Assert.Null(await store.ReadAsync(key, default));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => host.StartAsync(id, "private-goal", "1"));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => host.ReplayAsync(id));
            var auditor = new AgentIdentity("tenant", "audit", "audit-app");
            var foreign = auditor with
            {
                TenantId = "other"
            };
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.ReadAuditAsync(id, manager));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.ReadAuditAsync(id, foreign));
            var events = await host.ReadAuditAsync(id, auditor);
            var approval = Assert.Single(events, e => e.Kind == RunEventKind.ApprovalDecided);
            var manual = Assert.Single(events, e => e.Kind == RunEventKind.Reviewed);
            Assert.Equal(DecisionAudit.Create("crash", manager, true), approval.Audit);
            Assert.Equal(DecisionAudit.Create("crash", reviewer, true, "private-evidence"), manual.Audit);
            Assert.Equal(ApprovalChoice.Approve, approval.ApprovalChoice);
            Assert.Equal(preview.Request.OperationId, manual.OperationId);
            Assert.Equal(approval.OperationId, manual.OperationId);
            Assert.Equal("1", manual.DefinitionVersion);
            Assert.True(approval.At <= manual.At);
            Assert.Equal(done.Version, events[^1].Version);
            var summary = System.Text.Json.JsonSerializer.Serialize(events);
            Assert.DoesNotContain("private-", summary);
            Assert.DoesNotContain(manager.SubjectId, summary);
            Assert.DoesNotContain(reviewer.SubjectId, summary);
            Assert.DoesNotContain("Payload", summary);
            Assert.Equal(0, provider.Lookups);
            Assert.Equal(1, provider.Calls());
        }
        finally
        {
            File.Delete(provider.FilePath);
        }
    }

    [DatabaseFact]
    public async Task PurgedAuditKeepsOnlyAcceptedReferencesAndTheirOriginalOperation()
    {
        await using var db = DatabaseFactAttribute.Open();
        var store = new PostgresRunStore(db);
        var id = Guid.NewGuid().ToString("N");
        var provider = new Provider(id) { Clock = new OldClock(), ForgeFirstReference = true };
        var host = provider.Open(store);
        try
        {
            var state = await host.StartAsync(id, "private-goal", "1");
            while (state.Status == RunStatus.Running && state.Steps.Length < 3)
            {
                state = await host.StepAsync(id, state.Version);
            }

            var forged = Assert.IsType<DecisionStep>(state.Steps[^1]);
            Assert.Equal(GoalVerdict.Revise, forged.Verification?.Verdict);
            Assert.Equal(99999, Assert.Single(Assert.IsType<SubmitAnswer>(forged.Proposal).EvidenceSteps));
            var paused = await host.PauseAsync(id, state.Version);
            var resumed = await host.ResumeAsync(id, paused.Version);
            var done = await host.RunAsync(id, resumed.Version);
            Assert.Equal(RunStatus.Succeeded, done.Status);
            var operation = Assert.Single(done.Actions).Request.OperationId;
            var evidence = Assert.Single(done.Answer!.EvidenceSteps);
            await new AgentDatabaseMigrator(db).PurgeExpiredAsync();
            await Assert.ThrowsAsync<KeyNotFoundException>(() => host.ReplayAsync(id));

            var events = await host.ReadAuditAsync(id, new AgentIdentity("tenant", "audit", "desk"));
            Assert.DoesNotContain(events, entry => entry.Evidence.Contains(99999));
            var accepted = Assert.Single(events, entry => !entry.Evidence.IsEmpty);
            Assert.True(accepted.EvidenceAccepted);
            Assert.All(events.Where(entry => entry != accepted), entry => Assert.False(entry.EvidenceAccepted));
            Assert.Equal(RunEventKind.Recorded, accepted.Kind);
            Assert.Equal(AgentStopReason.Accepted, accepted.Reason);
            Assert.Equal(evidence, Assert.Single(accepted.Evidence));
            Assert.Equal(operation, Assert.Single(events, entry =>
                entry.Kind == RunEventKind.WriteRecorded && entry.Step == evidence).OperationId);
            Assert.Equal(1, provider.Calls());
        }
        finally
        {
            File.Delete(provider.FilePath);
        }
    }

    private sealed class OldClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(-40);
    }

    [DatabaseFact]
    public async Task ACallerRollbackCannotEraseTheIntentOfAnExternalWrite()
    {
        var id = Guid.NewGuid().ToString("N");
        var provider = new Provider(id);
        var sends = new List<(Guid Operation, bool Enlisted, bool Visible)>();
        provider.BeforeSend = async request =>
        {
            var enlisted = Transaction.Current is not null;
            using var isolated = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
            await using var observer = DatabaseFactAttribute.Open();
            var run = await provider.Open(new PostgresRunStore(observer)).GetAsync(id);
            var visible = run.Actions.Any(action => action.Request == request && action.Status == WriteStatus.Sending);
            sends.Add((request.OperationId, enlisted, visible));
        };

        try
        {
            await using var db = DatabaseFactAttribute.Open();
            var host = provider.Open(new PostgresRunStore(db));
            var initial = await host.StartAsync(id, "save", "1");
            Exception? error;
            using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
            {
                error = await Record.ExceptionAsync(() => host.RunAsync(id, initial.Version));
                // 模拟调用者回滚。外部账本独立于数据库，已发送的写入不会跟着撤销。
            }

            await using var fresh = DatabaseFactAttribute.Open();
            var restarted = provider.Open(new PostgresRunStore(fresh));
            var before = await restarted.ReplayAsync(id);
            Assert.Equal(initial.Version, before.Snapshot.Version);
            Assert.Equal(initial.Usage, before.Snapshot.Usage);
            var started = Assert.Single(before.Events);
            using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
            {
                var store = new PostgresRunStore(fresh);
                var key = new RunKey("crash", Actor, id);
                var row = await store.ReadAsync(key, default);
                Assert.NotNull(row);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    store.TryCommitAsync(key, 0, row, started, default).AsTask());
            }

            var previous = provider.Calls();
            var final = await restarted.RunAsync(id, before.Snapshot.Version);
            Assert.Equal(RunStatus.Succeeded, final.Status);
            Assert.True(error is InvalidOperationException && previous == 0,
                $"error={error?.GetType().Name}, before={previous}, after={provider.Calls()}, " +
                $"keys={sends.Select(s => s.Operation).Distinct().Count()}, " +
                $"enlisted/visible={string.Join(",", sends.Select(s => (s.Enlisted, s.Visible)))}");
            var operation = Assert.Single(final.Actions).Request.OperationId;
            Assert.Equal((operation, false, true), Assert.Single(sends));
            Assert.Equal(1, provider.Calls());
        }
        finally
        {
            File.Delete(provider.FilePath);
        }
    }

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

    [DatabaseFact]
    public async Task PendingApprovalAndLostOrderReceiptSurviveTwoProcessExits()
    {
        await using var db = DatabaseFactAttribute.Open();
        var store = new PostgresRunStore(db);
        if (Environment.GetEnvironmentVariable(CrashProcess.ChildKey) is { } key)
        {
            Assert.True(Guid.TryParseExact(key, "N", out _));
            var service = new Provider(key);
            var current = await service.Open(store, true).GetAsync(key);
            var point = current.Actions.IsEmpty ? "approval" : "external";
            await service.Open(new CrashStore(store, point), true).RunAsync(key, current.Version);
            return;
        }

        var id = Guid.NewGuid().ToString("N");
        var provider = new Provider(id);
        var reviewer = new AgentIdentity("tenant", "reviewer", "desk");
        var host = provider.Open(store, true);
        try
        {
            await host.StartAsync(id, "submit", "1");
            await CrashProcess.RunAsync(id, nameof(PendingApprovalAndLostOrderReceiptSurviveTwoProcessExits));
            var preview = await host.GetApprovalAsync(id, reviewer);
            Assert.Equal(RunStatus.WaitingApproval, (await host.ResumeAsync(id, preview.Version)).Status);
            var outsider = reviewer with
            {
                TenantId = "other"
            };
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.GetApprovalAsync(id, outsider));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                host.DecideAsync(id, outsider, preview, ApprovalChoice.Approve));
            var decisions = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                provider.Open(store, true).DecideAsync(id, reviewer, preview, ApprovalChoice.Approve)));
            Assert.Single(decisions.Select(d => d.Version).Distinct());
            Assert.Equal(0, provider.Calls());
            await CrashProcess.RunAsync(id, nameof(PendingApprovalAndLostOrderReceiptSurviveTwoProcessExits));
            var after = await host.GetAsync(id);
            Assert.Equal(1, provider.Calls());
            Assert.NotNull(Assert.Single(after.Actions).Approval?.ConsumedAt);
            var waiting = await host.RecoverAsync(id, after.Version, after.ExecutionId!.Value);
            Assert.Equal(RunStatus.NeedsReconciliation, waiting.Status);
            var checkedRun = await host.ReconcileAsync(id, waiting.Version, preview.Request.OperationId);
            var result = await host.RunAsync(id, checkedRun.Version);
            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.Equal(result.Version, (await host.DecideAsync(id, reviewer, preview, ApprovalChoice.Approve)).Version);
            var audit = await host.ReplayAsync(id);
            Assert.Single(audit.Events, e => e.Kind == RunEventKind.ApprovalDecided);
            Assert.Single(audit.Events, e => e.Kind == RunEventKind.WriteReserved);
            Assert.Equal(1, provider.Lookups);
            Assert.Equal(1, provider.Calls());
            Assert.Equal(preview.ApprovalId, Assert.Single(result.Steps.OfType<WriteObservation>()).ApprovalId);
        }
        finally
        {
            File.Delete(provider.FilePath);
        }
    }

    [DatabaseFact]
    public async Task DisabledOwnerAfterExternalCommitCanStillBeReconciled()
    {
        await using var db = DatabaseFactAttribute.Open();
        var store = new PostgresRunStore(db);
        if (Environment.GetEnvironmentVariable(CrashProcess.ChildKey) is { } key)
        {
            Assert.True(Guid.TryParseExact(key, "N", out _));
            var worker = new Provider(key).Open(new CrashStore(store, "external"), true);
            var current = await worker.GetAsync(key);
            await worker.RunAsync(key, current.Version);
            return;
        }

        var id = Guid.NewGuid().ToString("N");
        var provider = new Provider(id);
        var manager = new AgentIdentity("tenant", "reviewer", "desk");
        var inspector = new AgentIdentity("tenant", "accountant", "desk");
        var host = provider.Open(store, true);
        try
        {
            var start = await host.StartAsync(id, "submit", "1");
            await host.RunAsync(id, start.Version);
            var preview = await host.GetApprovalAsync(id, manager);
            await host.DecideAsync(id, manager, preview, ApprovalChoice.Approve);
            await CrashProcess.RunAsync(id, nameof(DisabledOwnerAfterExternalCommitCanStillBeReconciled));
            Assert.Equal(1, provider.Calls());
            provider.Disabled = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.GetAsync(id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.GetReconciliationAsync(id, inspector));
            var recovery = await host.GetWriteRecoveryAsync(id, inspector);
            Assert.Equal(preview.Request.OperationId, recovery.OperationId);
            var before = (await store.ReadEventsAsync(preview.Request.Scope, long.MaxValue, default))[^1];
            Assert.Equal(RunEventKind.WriteReserved, before.Kind);
            Assert.Equal(before.ExecutionId, recovery.ExecutionId);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                host.RecoverAsync(id, recovery.Version, recovery.ExecutionId));
            await Assert.ThrowsAsync<InvalidOperationException>(() => host.RecoverWriteAsync(id, inspector, recovery));
            provider.Stopped = recovery;
            var contenders = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
            {
                try
                {
                    return await provider.Open(store, true).RecoverWriteAsync(id, inspector, recovery);
                }
                catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException)
                {
                    return null;
                }
            }));
            var ticket = Assert.Single(contenders.OfType<ReconciliationTicket>());
            Assert.Equal(RunStatus.NeedsReconciliation, ticket.Status);
            Assert.Equal(recovery.Version + 1, ticket.Version);
            var done = await host.ReconcileAsAsync(id, inspector, ticket);
            Assert.Equal(RunStatus.Running, done.Status);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.RunAsync(id, done.Version));
            var history = await store.ReadEventsAsync(preview.Request.Scope, long.MaxValue, default);
            Assert.Single(history, e => e.Kind == RunEventKind.Interrupted);
            Assert.Single(history, e => e.Kind == RunEventKind.WriteReserved);
            Assert.Single(history, e => e.Kind == RunEventKind.Reserved);
            Assert.Equal(before.Usage, history[^1].Usage);
            Assert.Equal(1, provider.Calls());
            Assert.Equal(1, provider.Lookups);
            provider.Disabled = false;
            var action = Assert.Single((await host.GetAsync(id)).Actions);
            Assert.Equal(preview.Request, action.Request);
            Assert.Equal(WriteStatus.Confirmed, action.Status);
            Assert.NotNull(action.Approval?.ConsumedAt);
        }
        finally
        {
            File.Delete(provider.FilePath);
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
            if (saved && ((entry.Kind == RunEventKind.WriteRecorded && point == "local") ||
                (entry.Kind == RunEventKind.ApprovalRequested && point == "approval")))
            {
                Environment.Exit(87);
            }

            return saved;
        }
    }

    private sealed class Provider(string id) : IAgentAuthorization, IGoalVerifier, IDecisionSource, IWriteHandler, IApprovalGate, IResultReview, IAuditAccess, IWriteRecoveryAccess
    {
        internal TimeProvider? Clock
        {
            get; init;
        }
        internal bool ForgeFirstReference
        {
            get; init;
        }
        internal bool LoseReceipt
        {
            get; init;
        }
        internal Func<WriteRequest, Task>? BeforeSend
        {
            get; set;
        }

        internal string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, id + ".effect");
        internal int Lookups
        {
            get; private set;
        }
        internal int Calls() => File.Exists(FilePath) ? File.ReadAllLines(FilePath).Length : 0;

        public bool CanReadAudit(AgentIdentity auditor, RunKey scope) =>
            auditor.SubjectId == "audit" && scope == new RunKey("crash", Actor, id);

        public bool CanReview(AgentIdentity reviewer, WriteRequest request) => reviewer.SubjectId == "accountant";

        public bool CanApprove(AgentIdentity reviewer, WriteRequest request) => reviewer.SubjectId == "reviewer";

        public ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token) =>
            ValueTask.FromResult(TargetVerdict.Current);

        internal AgentWorkflowHost Open(IRunStore store, bool approval = false)
        {
            var contract = new ToolContract("save", "1", "保存", arg => arg == "A", v => v == "ok");
            var policy = new WritePolicy(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromSeconds(10));
            MutationTool tool = approval
                ? new ApprovalTool(contract, this, policy, this, TimeSpan.FromMinutes(4))
                : new SafeWriteTool(contract, this, policy);
            var limits = new AgentLimits(5, 3, 0, 2, TimeSpan.FromMinutes(5));
            return new AgentWorkflowHost(new AgentDefinition("crash", "1", limits, this, this, [tool], this, resultReview: this),
                Actor, store, Clock);
        }

        public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<AgentProposal>(context.Writes.Count == 0
                ? new WriteTool("save", "A")
                : new SubmitAnswer("ok", [ForgeFirstReference && context.Feedback is null ? 99999 : context.Writes[0].Number]));

        public WritePlan Prepare(AgentContext context, string argument) => new("draft", "A", "v1", argument, "保存 A");

        public async ValueTask<WriteReceipt> ExecuteAsync(WriteRequest request, CancellationToken token)
        {
            if (BeforeSend is not null)
            {
                await BeforeSend(request);
            }

            // 每次调用都追加一行。即使键相同，也能直接看出内核有没有多发一次请求。
            await File.AppendAllTextAsync(FilePath, request.Digest() + Environment.NewLine, token);
            if (LoseReceipt)
            {
                throw new TimeoutException();
            }

            return new WriteReceipt(request.OperationId, request.Digest(), WriteOutcome.Confirmed, "ok");
        }

        public async ValueTask<WriteReceipt> LookupAsync(WriteRequest request, CancellationToken token)
        {
            Lookups++;
            var recorded = (await File.ReadAllTextAsync(FilePath, token)).Trim();
            return new WriteReceipt(request.OperationId, recorded, WriteOutcome.Confirmed, "ok");
        }

        public bool Matches(WriteRequest request, string value) => value == "ok";
        internal bool Disabled
        {
            get; set;
        }

        internal WriteRecoveryTicket? Stopped
        {
            get; set;
        }

        public bool HasStopped(WriteRecoveryTicket ticket) => ticket == Stopped;

        public bool CanRecover(AgentIdentity inspector, WriteRequest request) => inspector.SubjectId == "accountant";

        public bool CanReconcile(AgentIdentity inspector, WriteRequest request) =>
            (inspector.SubjectId == "accountant" || inspector == Actor && !Disabled) &&
            request.Scope == new RunKey("crash", Actor, id);

        public bool CanRun(AgentIdentity actor, string domain) => !Disabled && actor == Actor;
        public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) => actor == Actor && tool == "save";
        public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
            new(context.Writes is [{ Value: "ok" }] ? GoalVerdict.Accepted : GoalVerdict.Rejected);
    }
}
