using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>仅计算本次预留和结算。只有持有执行权的进程能证明尚未派发，接管方必须保留原预留。</summary>
internal sealed class AgentBudget(AgentLimits limits, bool usesModel, decimal? maxRequestCost)
{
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

    internal static LoopState ReserveTool(LoopState state) => state with
    {
        Usage = state.Usage with
        {
            ToolCalls = state.Usage.ToolCalls + 1
        }
    };

    internal static LoopState ReleaseTool(LoopState state) => state with
    {
        Usage = state.Usage with
        {
            ToolCalls = state.Usage.ToolCalls - 1
        }
    };

    internal AgentStopReason? CheckDecision(LoopState state)
    {
        if (state.Attempts == 0 && state.Usage.Decisions >= limits.MaxDecisions)
        {
            return AgentStopReason.DecisionLimitReached;
        }

        return state.Attempts >= limits.MaxAttemptsPerDecision ? AgentStopReason.ModelFailed : null;
    }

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

    internal LoopState Settle(LoopState state, ModelReply reply)
    {
        var usage = state.Usage;
        if (reply.Cost < 0 || reply.Cost > maxRequestCost || reply.Tokens < 0)
        {
            return state.Stop(AgentStopReason.ModelFailed);
        }

        var cost = reply.Cost is { } actual ? usage.Cost - (maxRequestCost ?? 0) + actual : usage.Cost;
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
}
