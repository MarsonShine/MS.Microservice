using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

internal sealed class AgentRuntime(AgentDefinition definition, AgentIdentity actor, TimeProvider clock)
{
    private readonly AgentLimits limits = definition.Limits;
    internal AgentBudget Budget { get; } = new(definition.Limits, definition.Model is not null, definition.Model?.MaxRequestCost);

    // 工具可能先在外部生效。调用者若随后回滚，就会一并抹掉防止重复写入的操作键。
    internal static void RequireIndependentExecution()
    {
        if (System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("请先结束当前事务，再启动、推进或控制 Agent 运行。");
        }
    }

    // 每次重新进入运行都按原范围和版本取资料。内容不符时留住进度，宿主恢复原件后可从原版本继续。
    internal async ValueTask<AgentInput?> LoadInputAsync(string requestId, AgentInputReference? input,
        CancellationToken token)
    {
        if (input is null && definition.LoadInput is null)
        {
            return null;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (input is null || definition.LoadInput is not { } load)
        {
            throw new InvalidOperationException("运行的输入契约与当前宿主不匹配，请使用原版本的宿主。");
        }

        var key = new RunKey(definition.Domain, actor, requestId);
        var content = await load(key, input, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (content is null || AgentInputReference.Create(input.Id, input.Version, content) != input)
        {
            throw new InvalidOperationException("无法取得本次运行绑定的原始资料。请恢复原版本后再继续。");
        }

        return new AgentInput(input, content);
    }

    // 截止时间只在启动时确定。新运行的发送次数从零开始，旧快照缺少该字段时仍表示未知。
    internal LoopState Start(string goal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor.TenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor.SubjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor.AgentId);
        var deadline = limits.Timeout == Timeout.InfiniteTimeSpan
            ? DateTimeOffset.MaxValue
            : clock.GetUtcNow() + limits.Timeout;
        return new LoopState(goal, deadline, [], new AgentUsage
        {
            SentRequests = 0
        });
    }

    // 待重试的查询仍占一次工具额度。只有新决策才询问必做步骤，模型重试沿用原决策。
    internal LoopState Reserve(LoopState state, IReadOnlyList<WriteAction> actions, AgentInput? input)
    {
        if (Budget.CheckStep(state, clock.GetUtcNow()) is { } exceeded)
        {
            return state.Stop(exceeded);
        }

        if (CheckEvidence(state, actions) is { } unavailable)
        {
            return state.Stop(unavailable);
        }

        if (state.PendingRead is { } request)
        {
            var reason = definition.CheckRead(actor, request) ?? Budget.CheckTool(state);
            return reason.HasValue ? state.Stop(reason.Value) : AgentBudget.ReserveTool(state);
        }

        if (Budget.CheckDecision(state) is { } denied)
        {
            return state.Stop(denied);
        }

        if (state.Attempts == 0 && definition.Required is { } required)
        {
            try
            {
                if (Context(state, input) is not { } context)
                {
                    return state.Stop(AgentStopReason.AuthorizationFailed);
                }

                if (required(context) is { } proposed)
                {
                    if (AgentDefinition.ForStorage(proposed) is not { } known)
                    {
                        return state.Stop(AgentStopReason.InvalidProposal);
                    }

                    state = state with
                    {
                        Required = known
                    };
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return state.Stop(AgentStopReason.InvalidProposal);
            }
        }

        return Budget.ReserveDecision(state);
    }

    // 宿主退出时保留领取现场。运行期限耗尽则提交明确的停止原因，迟到的业务结果不能继续推进。
    internal async ValueTask<LoopState> ExecuteAsync(LoopState state, ProgressTracker progress,
        IReadOnlyList<WriteAction> actions, AgentInput? original, CancellationToken token)
    {
        var remaining = state.Deadline == DateTimeOffset.MaxValue
            ? Timeout.InfiniteTimeSpan
            : state.Deadline - clock.GetUtcNow();
        if (state.Deadline != DateTimeOffset.MaxValue && remaining <= TimeSpan.Zero)
        {
            return Budget.StopBeforeCall(state, AgentStopReason.DeadlineReached);
        }

        using var timeout = new CancellationTokenSource(remaining, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            var result = state.PendingRead is { } read
                ? await ReadAsync(state, read, progress, linked.Token).ConfigureAwait(false)
                : await DecideAsync(state, progress, actions, original, linked.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested || clock.GetUtcNow() >= state.Deadline)
            {
                // 迟到的结果不再推进任务，已经确认的实际费用仍要结算。
                return state with
                {
                    Usage = result.Usage,
                    StopReason = AgentStopReason.DeadlineReached
                };
            }

            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException &&
            (token.IsCancellationRequested || timeout.IsCancellationRequested))
        {
            // 有些驱动在取消时关闭连接并抛出 IOException。由触发取消的令牌区分宿主退出与运行到期。
            token.ThrowIfCancellationRequested();
            return state.Stop(AgentStopReason.DeadlineReached);
        }
    }

    // 查无记录可以触发补查。只有可识别的瞬时超时才重试，失败和非法结果都不能作为证据。
    private async ValueTask<LoopState> ReadAsync(LoopState state, ReadTool request, ProgressTracker progress, CancellationToken token)
    {
        var denied = AgentDefinition.CheckAccess(() => definition.Authorization.CanRun(actor, definition.Domain))
            ?? definition.CheckRead(actor, request);
        if (denied.HasValue)
        {
            return Budget.StopBeforeCall(state, denied.Value);
        }

        var tool = (QueryTool)definition.Tools[request.ToolName];
        using var timer = new CancellationTokenSource(tool.Timeout ?? Timeout.InfiniteTimeSpan, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timer.Token);
        string? value;
        try
        {
            value = await tool.Handler.ReadAsync(request.Query, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (error is TimeoutException || error is OperationCanceledException or IOException && timer.IsCancellationRequested))
        {
            return state.Append(new ReadTimeoutStep(state.Steps.Count + 1, request, tool.Contract.Version));
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            // 只有上面能识别的超时才可以重试。普通 I/O 失败不能自动消耗下一次工具额度。
            return state.Stop(AgentStopReason.ToolFailed);
        }

        token.ThrowIfCancellationRequested();
        if (value is not null && !AgentDefinition.Accepts(tool.Contract.AcceptsOutput, value))
        {
            return state.Stop(AgentStopReason.InvalidToolResult);
        }

        var observation = new ToolObservation(state.Steps.Count + 1, request, value, tool.Contract.Version);
        return state.Append(observation, progress.RecordRead(request, value) ? null : AgentStopReason.NoProgress);
    }

    // 受信脚本和验收器需要原件，模型只能接收 ModelContext 投影后的结果。工具授权不可用时不构造上下文。
    internal AgentContext? Context(LoopState state, AgentInput? input)
    {
        var tools = definition.VisibleTools(actor);
        return tools.IsDefault ? null : new AgentContext(state.Goal, tools,
            state.Steps.OfType<ToolObservation>().ToImmutableList(), state.Feedback)
        {
            Input = input,
            Writes = state.Steps.OfType<WriteObservation>().ToImmutableList()
        };
    }

    // 先执行必做提案，再按注册选择模型或受信脚本。模型只能引用本轮展示的证据，领域仍用原件验收。
    private async ValueTask<LoopState> DecideAsync(LoopState state, ProgressTracker progress,
        IReadOnlyList<WriteAction> actions, AgentInput? original, CancellationToken token)
    {
        if (CheckEvidence(state, actions) is { } denied)
        {
            return Budget.StopBeforeCall(state, denied);
        }

        if (Context(state, original) is not { } context)
        {
            return Budget.StopBeforeCall(state, AgentStopReason.AuthorizationFailed);
        }

        var presented = context;
        AgentProposal proposal;
        if (state.Required is { } required)
        {
            proposal = required;
        }
        else if (definition.Model is { } model)
        {
            var input = ModelContext.Build(definition, context, state.Format);
            if (input is null)
            {
                return Budget.StopBeforeCall(state, AgentStopReason.ContextUnavailable);
            }

            if (definition.MaxContextCharacters is { } limit && System.Text.Json.JsonSerializer.Serialize(input).Length > limit)
            {
                return Budget.StopBeforeCall(state, AgentStopReason.ContextTooLarge);
            }

            if (CheckEvidence(state, actions) is { } revoked)
            {
                return Budget.StopBeforeCall(state, revoked);
            }

            var attempt = await RequestModelAsync(state, model, input, token).ConfigureAwait(false);
            if (attempt.Proposal is null)
            {
                return attempt.State;
            }

            state = attempt.State;
            presented = input.Context;
            proposal = attempt.Proposal;
        }
        else
        {
            try
            {
                proposal = await definition.Script!.DecideAsync(context, token).ConfigureAwait(false);
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
            {
                return state.Stop(AgentStopReason.ModelFailed);
            }

            token.ThrowIfCancellationRequested();
        }

        // 等待模型回复期间，原本有权使用的证据可能已被收回。
        if (CheckEvidence(state, actions) is { } lost)
        {
            return state.Stop(lost);
        }

        if (AgentDefinition.ForStorage(proposal) is not { } known)
        {
            return state.Stop(AgentStopReason.InvalidProposal);
        }

        if (known is not SubmitAnswer answer)
        {
            return RecordProposal(state, known, token);
        }

        var check = Verify(context, presented, answer, token);
        if (check is null)
        {
            return state.Stop(AgentStopReason.VerifierFailed);
        }

        return CheckEvidence(state, actions) is { } failure
            ? state.Stop(failure)
            : RecordVerdict(state, progress, answer, check);
    }

    // 一次领取只调用一次网关。没有回执时保留预留，重试和格式降级都要重新领取。
    private async ValueTask<(LoopState State, AgentProposal? Proposal)> RequestModelAsync(
        LoopState state, IModelGateway model, ModelInput input, CancellationToken token)
    {
        ModelReply reply;
        try
        {
            reply = await model.SendAsync(input, token).ConfigureAwait(false);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            return (FailedAttempt(state, ModelFailure.Permanent), null);
        }

        token.ThrowIfCancellationRequested();
        if (reply is null)
        {
            return (FailedAttempt(state, ModelFailure.Permanent), null);
        }

        state = Budget.Settle(state, reply);
        if (state.StopReason is not null)
        {
            return (state, null);
        }

        if (reply.Proposal is null || reply.Failure.HasValue)
        {
            return (FailedAttempt(state, reply.Failure ?? ModelFailure.InvalidOutput), null);
        }

        return (state, reply.Proposal);
    }

    // 只有通过验收的候选答案可以交付。修改意见重复且答案与引用都没变时停止空转。
    private static LoopState RecordVerdict(LoopState state, ProgressTracker progress, SubmitAnswer answer,
        GoalVerification check)
    {
        var reason = check.Verdict switch
        {
            GoalVerdict.Accepted => AgentStopReason.Accepted,
            GoalVerdict.NeedsHelp => AgentStopReason.HelpRequested,
            GoalVerdict.Revise => progress.RecordRevision(answer, check.Feedback) ? (AgentStopReason?)null : AgentStopReason.NoProgress,
            _ => AgentStopReason.Rejected
        };
        return state.Append(new DecisionStep(state.Steps.Count + 1, answer, check), reason, check.Feedback);
    }

    // 提案通过校验后只记入下一步待办，真正派发前还需按当前权限重新检查。
    private LoopState RecordProposal(LoopState state, AgentProposal proposal, CancellationToken token)
    {
        try
        {
            proposal = definition.Normalize(proposal);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            return RejectArgument(state, proposal);
        }

        var stop = proposal switch
        {
            ReadTool read => definition.CheckRead(actor, read),
            WriteTool write => definition.CheckWrite(actor, write),
            RequestHelp => AgentStopReason.HelpRequested,
            _ => AgentStopReason.InvalidProposal
        };
        return stop == AgentStopReason.InvalidProposal
            ? RejectArgument(state, proposal)
            : state.Append(new DecisionStep(state.Steps.Count + 1, proposal), stop);
    }

    // 只保留注册过的工具名。未知名称和参数都可能包含模型复述的私有内容。
    private LoopState RejectArgument(LoopState state, AgentProposal proposal)
    {
        var safe = proposal switch
        {
            ReadTool read => new ReadTool(RegisteredName(read.ToolName), string.Empty),
            WriteTool write => new WriteTool(RegisteredName(write.ToolName), string.Empty),
            _ => proposal
        };
        var step = new DecisionStep(state.Steps.Count + 1, safe)
        {
            ValidationMessage = "请核对可用工具、允许字段、必填项和参数取值。"
        };
        return state.Append(step, AgentStopReason.InvalidProposal);

        string RegisteredName(string name) =>
            !string.IsNullOrWhiteSpace(name) && definition.Tools.ContainsKey(name) ? name : string.Empty;
    }

    // 选择器和验收器都会读到历史原件。必须先检查全部证据，包括本轮可能被筛掉的事实。
    internal AgentStopReason? CheckEvidence(LoopState state, IReadOnlyList<WriteAction> actions) =>
        AgentDefinition.CheckAccess(() => definition.Authorization.CanRun(actor, definition.Domain) &&
            actions.All(action => definition.CanReadEvidence(actor, action.Request.Tool, action.Request.Argument)) &&
            state.Steps.OfType<ToolObservation>().All(item =>
                definition.CanReadEvidence(actor, item.Request.ToolName, item.Request.Query)));

    // 失败尝试占用步骤，沿用本次决策的尝试次数。只有格式、瞬时失败和动作纠错有下一次机会。
    private LoopState FailedAttempt(LoopState state, ModelFailure failure)
    {
        var step = new ModelAttemptStep(state.Steps.Count + 1, failure, state.Format);
        state = state with
        {
            Steps = state.Steps.Add(step)
        };
        if (failure == ModelFailure.Permanent || state.Attempts >= limits.MaxAttemptsPerDecision)
        {
            return state.Stop(AgentStopReason.ModelFailed);
        }

        return failure switch
        {
            ModelFailure.UnsupportedFormat when state.Format == ModelFormat.Schema => state with { Format = ModelFormat.Json },
            ModelFailure.UnsupportedFormat when state.Format == ModelFormat.Json => state with { Format = ModelFormat.Text },
            ModelFailure.Transient => state,
            ModelFailure.InvalidOutput => state with { Feedback = "请只返回符合约定结构的一个 JSON 动作。" },
            _ => state.Stop(AgentStopReason.ModelFailed)
        };
    }

    private GoalVerification? Verify(AgentContext context, AgentContext presented, SubmitAnswer answer,
        CancellationToken token)
    {
        // 步号由内核分配。先确认引用指向有效查询或已核实的写入，再让领域判断证据能否支持结论。
        if (answer.EvidenceSteps.IsDefaultOrEmpty || !answer.EvidenceSteps.All(HasEvidence))
        {
            return new GoalVerification(GoalVerdict.Revise, "请引用本次运行中查到有效内容的步骤。");
        }

        try
        {
            return definition.Verifier.Verify(context, answer);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
        {
            return null;
        }

        bool HasEvidence(int number) =>
            presented.Writes.Any(item => item.Number == number) ||
            presented.Observations.Any(item => item.Number == number && !string.IsNullOrWhiteSpace(item.Value));
    }
}
