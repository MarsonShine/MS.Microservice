using Microsoft.Agents.AI.Workflows;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

// 图只保存无状态的执行器。每次调用单独传递运行数据，分支互斥，避免不同请求共享证据或预算。
internal sealed class AgentWorkflow(AgentRuntime runtime, LoopState initial, AgentInput? original,
    AgentWorkflowHost? host = null, RunState? saved = null, bool continuous = true)
{
    private static readonly System.Diagnostics.ActivitySource Source = new("Microsoft.Agents.AI.Workflows");
    private static readonly Lazy<Workflow> Graph = new(() => Build(false));
    private static readonly Lazy<Workflow> TracedGraph = new(() => Build(true));
    private ProgressTracker progress = new();
    private AgentContext? context;
    private AgentContext? presented;
    private AgentProposal? proposal;
    private CancellationToken caller;
    private AgentIdentity? inspector;

    internal LoopState State { get; private set; } = initial;
    internal RunState? Saved { get; private set; } = saved;
    private IReadOnlyList<WriteAction> Actions => Saved?.Actions ?? [];
    private bool UsesModel => runtime.UsesModel;
    private bool Running => host is null ? State.StopReason is null : Saved?.Status == Abstractions.RunStatus.Running;
    private bool Continue => continuous && Running;
    private bool CanExecute => Running || Saved?.Owner is not null;

    internal async Task RunAsync(CancellationToken token, AgentIdentity? inspector = null)
    {
        // 并发执行环境的节点令牌可能晚于宿主取消。节点直接观察宿主令牌，防止取消后继续调用工具。
        token.ThrowIfCancellationRequested();
        caller = token;
        this.inspector = inspector;
        var graph = Source.HasListeners() ? TracedGraph : Graph;
        await using var run = await InProcessExecution.Concurrent.RunAsync(graph.Value, this).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (run.OutgoingEvents.OfType<WorkflowErrorEvent>().FirstOrDefault() is { Exception: { } error })
        {
            // 只拆掉 MAF 调用处理程序时添加的一层包装，保留存储异常的类型和原始堆栈。
            var cause = error is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : error;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
        }

        if (!run.OutgoingEvents.OfType<WorkflowOutputEvent>().Any())
        {
            throw new InvalidOperationException("工作流未到达结束节点。");
        }
    }

    private static Workflow Build(bool trace)
    {
        var reserve = Node("reserve", (w, t) => w.ReserveAsync(t));
        var prepare = Node("prepare", (w, t) => w.PrepareAsync(t));
        var claim = Node("claimWrite", (w, t) => w.ClaimWriteAsync(t));
        var lookup = Node("lookupOriginal", (w, t) => w.DispatchAsync(t));
        var dispatch = Node("dispatch", (w, t) => w.DispatchAsync(t));
        var read = Node("read", (w, t) => w.ExecuteAsync(w.ReadAsync, t));
        var required = Node("required", (w, t) => w.ExecuteAsync(w.RequiredAsync, t));
        var script = Node("script", (w, t) => w.ExecuteAsync(w.ScriptAsync, t));
        var model = Node("model", (w, t) => w.ExecuteAsync(w.ModelAsync, t));
        var check = Node("check", (w, t) => w.CheckAsync(t));
        var review = Node("review", (w, t) => w.ReviewAsync(t));
        var save = Node("save", (w, t) => w.SaveAsync(t));
        var finish = ((Func<AgentWorkflow, bool>)(_ => true)).BindAsExecutor("finish", threadsafe: true);

        void Next(SwitchBuilder branches) => branches
            .AddCase<AgentWorkflow>(w => w!.Continue, [reserve])
            .WithDefault([finish]);

        var builder = new WorkflowBuilder(reserve)
            .AddSwitch(reserve, branches => branches
                .AddCase<AgentWorkflow>(w => w!.inspector is not null && w.Saved?.Owner is not null, [lookup])
                .AddCase<AgentWorkflow>(w => w!.inspector is not null || !w.CanExecute, [finish])
                .AddCase<AgentWorkflow>(w => w!.Saved?.Pending is not null, [claim])
                .AddCase<AgentWorkflow>(w => w!.State.PendingWrite is not null, [prepare])
                .AddCase<AgentWorkflow>(w => w!.State.PendingRead is not null, [read])
                .AddCase<AgentWorkflow>(w => w!.State.Required is not null, [required])
                .AddCase<AgentWorkflow>(w => w!.UsesModel, [model])
                .WithDefault([script]))
            .AddEdge(required, check)
            .AddEdge(script, check)
            .AddEdge(model, check)
            .AddSwitch(check, branches => branches
                .AddCase<AgentWorkflow>(w => w!.proposal is SubmitAnswer && w.State.StopReason is null, [review])
                .WithDefault([save]))
            .AddEdge(review, save)
            .AddEdge(read, save)
            .AddSwitch(save, Next)
            .AddSwitch(prepare, Next)
            .AddSwitch(claim, branches => branches
                .AddCase<AgentWorkflow>(w => w!.Saved?.Owner is not null, [dispatch])
                .AddCase<AgentWorkflow>(w => w!.Continue, [reserve])
                .WithDefault([finish]))
            .AddEdge(lookup, finish)
            .AddSwitch(dispatch, Next)
            .WithOutputFrom(finish);

        if (trace)
        {
            builder.WithOpenTelemetry(options =>
            {
                options.DisableMessageSend = true;
                options.DisableEdgeGroupProcess = true;
            }, Source);
        }

        return builder.Build();
    }

    private static ExecutorBinding Node(string name, Func<AgentWorkflow, CancellationToken, ValueTask> action)
    {
        async ValueTask<AgentWorkflow> Execute(AgentWorkflow work, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            work.caller.ThrowIfCancellationRequested();
            await action(work, work.caller).ConfigureAwait(false);
            return work;
        }

        return ((Func<AgentWorkflow, CancellationToken, ValueTask<AgentWorkflow>>)Execute).BindAsExecutor(name, threadsafe: true);
    }

    private async ValueTask ReserveAsync(CancellationToken token)
    {
        proposal = null;
        context = presented = null;
        if (host is null)
        {
            State = runtime.Reserve(State, [], original);
            return;
        }

        if (inspector is not null)
        {
            Saved = await host.ClaimLookupAsync(Saved!, inspector, token).ConfigureAwait(false);
            return;
        }

        Saved = await host.ClaimAsync(Saved!, original, token).ConfigureAwait(false);
        if (Saved is not null)
        {
            State = Saved.Loop;
            progress = ProgressTracker.Restore(State.Steps);
        }
    }

    private async ValueTask PrepareAsync(CancellationToken token)
    {
        Saved = await host!.PrepareAsync(Saved!, State.PendingWrite!, original, token).ConfigureAwait(false);
    }

    private async ValueTask ClaimWriteAsync(CancellationToken token)
    {
        Saved = await host!.ClaimWriteAsync(Saved!, Saved!.Pending!, token).ConfigureAwait(false);
    }

    private async ValueTask DispatchAsync(CancellationToken token)
    {
        Saved = await host!.IssueAsync(Saved!, token).ConfigureAwait(false);
    }

    private async ValueTask ExecuteAsync(Func<CancellationToken, ValueTask<LoopState>> action, CancellationToken token)
    {
        State = await runtime.WithDeadlineAsync(State, action, token).ConfigureAwait(false);
    }

    private ValueTask<LoopState> ReadAsync(CancellationToken token) =>
        runtime.ReadAsync(State, State.PendingRead!, progress, token);

    private AgentStopReason? LoadContext()
    {
        if (runtime.CheckEvidence(State, Actions) is { } denied)
        {
            return denied;
        }

        context = presented = runtime.Context(State, original);
        return context is null ? AgentStopReason.AuthorizationFailed : null;
    }

    private ValueTask<LoopState> RequiredAsync(CancellationToken token)
    {
        proposal = State.Required;
        return ValueTask.FromResult(LoadContext() is { } denied ? runtime.Budget.StopBeforeCall(State, denied) : State);
    }

    private async ValueTask<LoopState> ScriptAsync(CancellationToken token)
    {
        if (LoadContext() is { } denied)
        {
            return runtime.Budget.StopBeforeCall(State, denied);
        }

        var result = await runtime.AskScriptAsync(State, context!, token).ConfigureAwait(false);
        proposal = result.Proposal;
        return result.State;
    }

    private async ValueTask<LoopState> ModelAsync(CancellationToken token)
    {
        if (LoadContext() is { } denied)
        {
            return runtime.Budget.StopBeforeCall(State, denied);
        }

        var result = await runtime.AskModelAsync(State, context!, Actions, token).ConfigureAwait(false);
        proposal = result.Proposal;
        presented = result.Presented;
        return result.State;
    }

    private ValueTask CheckAsync(CancellationToken token)
    {
        if (proposal is null || State.StopReason.HasValue)
        {
            return ValueTask.CompletedTask;
        }

        proposal = AgentDefinition.ForStorage(proposal);
        var result = runtime.CheckEvidence(State, Actions) is { } lost
            ? State.Stop(lost)
            : proposal switch
            {
                null => State.Stop(AgentStopReason.InvalidProposal),
                SubmitAnswer => State,
                _ => runtime.RecordProposal(State, proposal, token)
            };
        State = runtime.CheckDeadline(State, result);
        return ValueTask.CompletedTask;
    }

    private ValueTask ReviewAsync(CancellationToken token)
    {
        var result = runtime.Review(State, progress, Actions, context!, presented!, (SubmitAnswer)proposal!, token);
        State = runtime.CheckDeadline(State, result);
        return ValueTask.CompletedTask;
    }

    private async ValueTask SaveAsync(CancellationToken token)
    {
        if (host is not null)
        {
            Saved = await host.SaveResultAsync(Saved!, State, token).ConfigureAwait(false);
        }
    }
}
