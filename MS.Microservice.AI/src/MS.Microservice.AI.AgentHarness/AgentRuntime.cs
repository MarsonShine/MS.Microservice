using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>同一逻辑决策的重试沿用原上下文，但每次都先扣减一次请求额度。</summary>
internal sealed record LoopState(
    string Goal,
    DateTimeOffset Deadline,
    ImmutableList<AgentStep> Steps,
    AgentUsage Usage,
    AgentStopReason? StopReason = null,
    int Attempts = 0,
    ModelFormat Format = ModelFormat.Schema,
    string? Feedback = null,
    AgentProposal? Required = null)
{
    internal ReadTool? PendingRead => Steps.LastOrDefault() switch
    {
        DecisionStep { Proposal: ReadTool read } => read,
        ReadTimeoutStep failed => failed.Request,
        _ => null
    };
    internal WriteTool? PendingWrite => Steps.LastOrDefault() is DecisionStep { Proposal: WriteTool write } ? write : null;

    internal LoopState Stop(AgentStopReason reason) => this with { StopReason = reason };

    internal LoopState Append(AgentStep step, AgentStopReason? stop = null, string? feedback = null) =>
        this with
        {
            Steps = Steps.Add(step),
            StopReason = stop,
            Feedback = feedback,
            Required = null,
            Attempts = 0
        };
}

internal sealed class AgentRuntime(AgentDefinition definition, AgentIdentity actor, TimeProvider clock)
{
    private readonly AgentLimits limits = definition.Limits;

    // 工具可能先在外部生效。调用者若随后回滚，就会一并抹掉防止重复写入的操作键。
    internal static void RequireIndependentExecution()
    {
        if (System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("请先结束当前事务，再启动、推进或控制 Agent 运行。");
        }
    }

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

    internal LoopState Reserve(LoopState state, IReadOnlyList<WriteAction> actions, AgentInput? input)
    {
        if (state.Steps.Count >= limits.MaxSteps)
        {
            return state.Stop(AgentStopReason.StepLimitReached);
        }

        if (clock.GetUtcNow() >= state.Deadline)
        {
            return state.Stop(AgentStopReason.DeadlineReached);
        }

        if (!CanSeeEvidence(state, actions))
        {
            return state.Stop(AgentStopReason.AccessDenied);
        }

        var usage = state.Usage;
        if (state.PendingRead is { } request)
        {
            if (definition.CheckRead(actor, request) is { } reason)
            {
                return state.Stop(reason);
            }

            return usage.ToolCalls >= limits.MaxToolCalls
                ? state.Stop(AgentStopReason.ToolLimitReached)
                : state with
                {
                    Usage = usage with
                    {
                        ToolCalls = usage.ToolCalls + 1
                    }
                };
        }

        if (state.Attempts == 0)
        {
            if (usage.Decisions >= limits.MaxDecisions)
            {
                return state.Stop(AgentStopReason.DecisionLimitReached);
            }

            usage = usage with
            {
                Decisions = usage.Decisions + 1
            };
            if (definition.Required is { } required)
            {
                try
                {
                    state = state with
                    {
                        Required = required(Context(state, input))
                    };
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    return state.Stop(AgentStopReason.InvalidProposal);
                }
            }
        }
        else if (state.Attempts >= limits.MaxAttemptsPerDecision)
        {
            return state.Stop(AgentStopReason.ModelFailed);
        }

        if (state.Required is null && definition.Model is { } model)
        {
            if (usage.Requests >= limits.MaxRequests)
            {
                return state.Stop(AgentStopReason.RequestLimitReached);
            }

            var reserve = model.MaxRequestCost ?? 0;
            if (limits.MaxCost is { } cap && reserve > cap - usage.Cost)
            {
                return state.Stop(AgentStopReason.CostLimitReached);
            }

            // 发出请求后可能收不到回执。先按上界记账，只有收到可信用量才能退回差额。
            usage = usage with
            {
                Requests = usage.Requests + 1,
                Cost = usage.Cost + reserve,
                UnreportedRequests = usage.UnreportedRequests + 1
            };
        }

        return state with
        {
            Usage = usage,
            Attempts = state.Attempts + 1
        };
    }

    internal async ValueTask<LoopState> ExecuteAsync(LoopState state, ProgressTracker progress,
        IReadOnlyList<WriteAction> actions, AgentInput? original, CancellationToken token)
    {
        var remaining = state.Deadline == DateTimeOffset.MaxValue
            ? Timeout.InfiniteTimeSpan
            : state.Deadline - clock.GetUtcNow();
        if (state.Deadline != DateTimeOffset.MaxValue && remaining <= TimeSpan.Zero)
        {
            return StopBeforeCall(state, AgentStopReason.DeadlineReached);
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
        catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            return state.Stop(AgentStopReason.DeadlineReached);
        }
    }

    private async ValueTask<LoopState> ReadAsync(LoopState state, ReadTool request, ProgressTracker progress, CancellationToken token)
    {
        if (!definition.Authorization.CanRun(actor, definition.Domain) || definition.CheckRead(actor, request).HasValue)
        {
            return StopBeforeCall(state, AgentStopReason.AccessDenied);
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
            (error is TimeoutException || error is OperationCanceledException && timer.IsCancellationRequested))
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

    internal AgentContext Context(LoopState state, AgentInput? input) =>
        new(state.Goal, definition.VisibleTools(actor), state.Steps.OfType<ToolObservation>().ToImmutableList(), state.Feedback)
        {
            Input = input,
            Writes = state.Steps.OfType<WriteObservation>().ToImmutableList()
        };

    private async ValueTask<LoopState> DecideAsync(LoopState state, ProgressTracker progress,
        IReadOnlyList<WriteAction> actions, AgentInput? original, CancellationToken token)
    {
        if (!CanSeeEvidence(state, actions))
        {
            return StopBeforeCall(state, AgentStopReason.AccessDenied);
        }

        var context = Context(state, original);
        var presented = context;
        AgentProposal proposal;
        if (state.Required is { } required)
        {
            proposal = required;
        }
        else if (definition.Model is { } model)
        {
            var visible = ModelContext.Project(definition, context);
            if (visible is null)
            {
                return StopBeforeCall(state, AgentStopReason.ContextUnavailable);
            }

            var tools = visible.AvailableTools.Select(name =>
                new ToolDescription(name, definition.Tools[name].Contract.Description,
                    definition.Tools[name] is MutationTool ? "write" : "read")
                {
                    ArgumentSchema = definition.Tools[name].Contract.ArgumentSchema
                }).ToImmutableArray();
            presented = visible;
            var input = new ModelInput(visible, tools, state.Format);
            if (definition.MaxContextCharacters is { } limit && System.Text.Json.JsonSerializer.Serialize(input).Length > limit)
            {
                return StopBeforeCall(state, AgentStopReason.ContextTooLarge);
            }

            if (!CanSeeEvidence(state, actions))
            {
                return StopBeforeCall(state, AgentStopReason.AccessDenied);
            }

            ModelReply reply;
            try
            {
                reply = await model.SendAsync(input, token).ConfigureAwait(false);
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
            {
                return FailedAttempt(state, ModelFailure.Permanent);
            }

            token.ThrowIfCancellationRequested();
            if (reply is null)
            {
                return FailedAttempt(state, ModelFailure.Permanent);
            }

            if (reply is { Failure: ModelFailure.InputTooLarge, Tokens: null, Cost: null, Proposal: null })
            {
                return StopBeforeCall(state, AgentStopReason.ContextTooLarge);
            }

            state = Settle(state, model, reply);
            if (state.StopReason is not null)
            {
                return state;
            }

            if (reply.Proposal is null || reply.Failure.HasValue)
            {
                return FailedAttempt(state, reply.Failure ?? ModelFailure.InvalidOutput);
            }

            proposal = reply.Proposal;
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
        if (!CanSeeEvidence(state, actions))
        {
            return state.Stop(AgentStopReason.AccessDenied);
        }

        var number = state.Steps.Count + 1;
        if (proposal is SubmitAnswer answer)
        {
            GoalVerification check;
            try
            {
                check = Verify(context, presented, answer);
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OutOfMemoryException)
            {
                return state.Stop(AgentStopReason.VerifierFailed);
            }

            if (check is null)
            {
                return state.Stop(AgentStopReason.VerifierFailed);
            }

            if (!CanSeeEvidence(state, actions))
            {
                return state.Stop(AgentStopReason.AccessDenied);
            }

            var reason = check.Verdict switch
            {
                GoalVerdict.Accepted => AgentStopReason.Accepted,
                GoalVerdict.NeedsHelp => AgentStopReason.HelpRequested,
                GoalVerdict.Revise => progress.RecordRevision(answer, check.Feedback) ? (AgentStopReason?)null : AgentStopReason.NoProgress,
                _ => AgentStopReason.Rejected
            };
            return state.Append(new DecisionStep(number, proposal, check), reason, check.Feedback);
        }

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
            : state.Append(new DecisionStep(number, proposal), stop);
    }

    private static LoopState RejectArgument(LoopState state, AgentProposal proposal)
    {
        var safe = proposal switch
        {
            ReadTool read => new ReadTool(read.ToolName, string.Empty),
            WriteTool write => new WriteTool(write.ToolName, string.Empty),
            _ => proposal
        };
        var step = new DecisionStep(state.Steps.Count + 1, safe)
        {
            ValidationMessage = "请核对可用工具、允许字段、必填项和参数取值。"
        };
        return state.Append(step, AgentStopReason.InvalidProposal);
    }

    internal bool CanSeeEvidence(LoopState state, IReadOnlyList<WriteAction> actions) =>
        definition.Authorization.CanRun(actor, definition.Domain) &&
        actions.All(action => definition.CanReadEvidence(actor, action.Request.Tool, action.Request.Argument)) &&
        state.Steps.OfType<ToolObservation>().All(item =>
            definition.CanReadEvidence(actor, item.Request.ToolName, item.Request.Query));

    internal LoopState StopBeforeCall(LoopState state, AgentStopReason reason)
    {
        var usage = state.Usage;
        if (state.PendingRead is not null)
        {
            usage = usage with
            {
                ToolCalls = usage.ToolCalls - 1
            };
        }
        else if (state.Required is null && definition.Model is { } model)
        {
            usage = usage with
            {
                Requests = usage.Requests - 1,
                Cost = usage.Cost - (model.MaxRequestCost ?? 0),
                UnreportedRequests = usage.UnreportedRequests - 1
            };
        }

        return state with
        {
            StopReason = reason,
            Usage = usage
        };
    }

    private static LoopState Settle(LoopState state, IModelGateway model, ModelReply reply)
    {
        var usage = state.Usage;
        if (reply.Cost < 0 || reply.Cost > model.MaxRequestCost || reply.Tokens < 0)
        {
            return state.Stop(AgentStopReason.ModelFailed);
        }

        var cost = reply.Cost is { } actual ? usage.Cost - (model.MaxRequestCost ?? 0) + actual : usage.Cost;
        return state with
        {
            Usage = usage with
            {
                SentRequests = usage.SentRequests + 1,
                Tokens = usage.Tokens + (reply.Tokens ?? 0),
                Cost = cost,
                UnreportedRequests = usage.UnreportedRequests - (reply.Tokens.HasValue ? 1 : 0)
            }
        };
    }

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

    private GoalVerification Verify(AgentContext context, AgentContext presented, SubmitAnswer answer)
    {
        // 步号由内核分配。先确认引用指向有效查询或已核实的写入，再让领域判断证据能否支持结论。
        if (answer.EvidenceSteps.IsDefaultOrEmpty || !answer.EvidenceSteps.All(HasEvidence))
        {
            return new GoalVerification(GoalVerdict.Revise, "请引用本次运行中查到有效内容的步骤。");
        }

        return definition.Verifier.Verify(context, answer);

        bool HasEvidence(int number) =>
            presented.Writes.Any(item => item.Number == number) ||
            presented.Observations.Any(item => item.Number == number && !string.IsNullOrWhiteSpace(item.Value));
    }
}
