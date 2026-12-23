using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>跟踪每一步占用的额度，在拿到调用结果后结算费用。</summary>
internal sealed class AgentBudget(AgentLimits limits, bool usesModel, decimal? maxRequestCost)
{
    // 步数和时间都已用完时，优先返回 StepLimitReached。
    internal AgentStopReason? CheckStep(LoopState state, DateTimeOffset now)
    {
        if (state.Steps.Count >= limits.MaxSteps)
        {
            return AgentStopReason.StepLimitReached;
        }

        return now >= state.Deadline ? AgentStopReason.DeadlineReached : null;
    }

    internal AgentStopReason? CheckTool(LoopState state) =>
        state.Usage.ToolCalls >= limits.MaxToolCalls ? AgentStopReason.ToolLimitReached : null;

    // 先扣次数再调用工具。进程若在调用途中退出，下一个进程就无法判断工具到底有没有执行。
    internal static LoopState ReserveTool(LoopState state) => state with
    {
        Usage = state.Usage with
        {
            ToolCalls = state.Usage.ToolCalls + 1
        }
    };

    // 只有执行这一步的进程能确认工具还没被调用。接手的进程不能因为没看到结果就退回次数。
    internal static LoopState ReleaseTool(LoopState state) => state with
    {
        Usage = state.Usage with
        {
            ToolCalls = state.Usage.ToolCalls - 1
        }
    };

    // 例如，模型不支持指定格式，换个格式再试仍算同一次决策，但不能超过这次决策的尝试次数上限。
    internal AgentStopReason? CheckDecision(LoopState state)
    {
        if (state.Attempts == 0 && state.Usage.Decisions >= limits.MaxDecisions)
        {
            return AgentStopReason.DecisionLimitReached;
        }

        return state.Attempts >= limits.MaxAttemptsPerDecision ? AgentStopReason.ModelFailed : null;
    }

    // 脚本或必做步骤可以直接给出下一步。只有需要询问模型时，才额外预留一次请求的额度和费用。
    internal LoopState ReserveDecision(LoopState state)
    {
        var usage = state.Usage;
        if (state.Attempts == 0)
        {
            usage = usage with
            {
                Decisions = usage.Decisions + 1
            };
        }

        if (state.Required is null && usesModel)
        {
            if (usage.Requests >= limits.MaxRequests)
            {
                return state.Stop(AgentStopReason.RequestLimitReached);
            }

            var reserve = maxRequestCost ?? 0;
            if (reserve > (limits.MaxCost ?? decimal.MaxValue) - usage.Cost)
            {
                return state.Stop(AgentStopReason.CostLimitReached);
            }

            // 若发出请求后断线，服务商仍可能计费。先预留单次最高费用，拿到可信用量后再退回差额。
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

    // 调用前就停止时，退回这次请求或工具调用的额度。已经计入的决策次数不变。
    internal LoopState StopBeforeCall(LoopState state, AgentStopReason reason)
    {
        if (state.PendingRead is not null)
        {
            return ReleaseTool(state).Stop(reason);
        }

        if (!usesModel || state.Required is not null)
        {
            return state.Stop(reason);
        }

        var usage = state.Usage;
        return state with
        {
            StopReason = reason,
            Usage = usage with
            {
                Requests = usage.Requests - 1,
                Cost = usage.Cost - (maxRequestCost ?? 0),
                UnreportedRequests = usage.UnreportedRequests - 1
            }
        };
    }

    // 旧快照没记录发过多少次请求。即使这一次收到了回复，累计发送次数也只能保留为未知。
    internal LoopState Settle(LoopState state, ModelReply reply)
    {
        var hasReceipt = reply.Proposal is not null || reply.Tokens.HasValue || reply.Cost.HasValue;
        if (!hasReceipt && reply.WasSent != true)
        {
            if (reply.Failure == ModelFailure.InputTooLarge)
            {
                return StopBeforeCall(state, AgentStopReason.ContextTooLarge);
            }

            return reply.WasSent == false ? StopBeforeCall(state, AgentStopReason.ModelFailed) : state;
        }

        var usage = state.Usage with
        {
            SentRequests = state.Usage.SentRequests + 1
        };
        if (reply.WasSent == false || reply.Tokens < 0 || reply.Cost < 0 || reply.Failure == ModelFailure.InputTooLarge)
        {
            // 例如，网关说请求没有发出，却又返回了用量。此时不能退回预留金额，也不能执行返回的动作。
            return state with
            {
                Usage = usage,
                StopReason = AgentStopReason.ModelUsageInvalid
            };
        }

        var invalid = reply.Failure == ModelFailure.InvalidUsage || reply.Cost > maxRequestCost;
        if (reply.Tokens is { } tokens)
        {
            usage = usage with
            {
                Tokens = usage.Tokens + tokens,
                UnreportedRequests = usage.UnreportedRequests - 1
            };
        }

        // 没有可信用量就不退差额。如果服务商报出的费用超过预留金额，仍要记下实际费用并停止后续请求。
        if (reply.Cost is { } actual && (reply.Tokens.HasValue || actual > (maxRequestCost ?? 0)))
        {
            var previous = usage.Cost - (maxRequestCost ?? 0);
            if (actual > decimal.MaxValue - previous)
            {
                invalid = true;
            }
            else
            {
                usage = usage with
                {
                    Cost = previous + actual
                };
            }
        }

        return state with
        {
            Usage = usage,
            StopReason = invalid ? AgentStopReason.ModelUsageInvalid : null
        };
    }
}