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

    // 恢复任务时要读回当初使用的那份资料。即使版本号相同，也得核对内容，免得用改过的原文解释旧证据。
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

    // 只在新建任务时计算截止时间并把发送次数设为零。恢复旧任务时不能重算期限，也不能把缺失的计数当成零。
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

    // 查询超时后再试一次，要再扣一次工具调用次数。模型重试仍属于同一次决策，不能重新安排必做步骤。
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

    // 调用方取消时，向上传递取消异常，宿主稍后仍可恢复任务。任务本身到期时，记录 DeadlineReached。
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
                // 回复来得太晚，不能再执行其中的建议，但这次调用产生的费用仍要计入预算。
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
            // 有些驱动取消请求时会关闭连接，抛出 IOException。要看哪个令牌被取消，才能分清是调用方中止还是任务到期。
            token.ThrowIfCancellationRequested();
            return state.Stop(AgentStopReason.DeadlineReached);
        }
    }

    // 没查到记录也有用，例如可以改查补充凭证。查询失败或返回的数据不合要求时，不能当作“查无记录”处理。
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
            // 普通 I/O 错误未必是超时，直接重试可能白白用掉下一次查询机会。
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

    // 脚本和验收器要核对原文，不能把这份上下文直接发给模型。发送前由 ModelContext 选出允许公开的字段。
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

    // 有必做步骤时直接采用它，不再询问模型或脚本。模型只能引用本轮看到的证据，验收时仍要查原文。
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

        // 模型回复前，用户可能已失去查看某条证据的权限。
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

    // 这里每次只调用一次网关。即使只是换个格式再试，也得先回到主循环检查剩余预算。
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

    // 答案、引用和修改意见都与上次相同，继续要求修改只会重复同一轮对话。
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

    // 这里只记录下一步的建议。等到真正调用工具时，用户的权限可能已经变了。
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

    // 模型可能把用户资料填进工具名或参数里。记录无效请求时丢弃参数，工具名只保留已注册的名称。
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

    // 筛选证据的代码本身就能看到全部原文。若先筛选再检查权限，已经无权查看的资料也会被读到。
    internal AgentStopReason? CheckEvidence(LoopState state, IReadOnlyList<WriteAction> actions) =>
        AgentDefinition.CheckAccess(() => definition.Authorization.CanRun(actor, definition.Domain) &&
            actions.All(action => definition.CanReadEvidence(actor, action.Request.Tool, action.Request.Argument)) &&
            state.Steps.OfType<ToolObservation>().All(item =>
                definition.CanReadEvidence(actor, item.Request.ToolName, item.Request.Query)));

    // 失败也占一步。重试时保留已有的尝试次数，否则每次改格式都会重置重试上限。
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
        // 内核只检查本轮能否引用这些步骤。至于证据能否支持答案，例如订单是否属于该用户，由业务规则判断。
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
