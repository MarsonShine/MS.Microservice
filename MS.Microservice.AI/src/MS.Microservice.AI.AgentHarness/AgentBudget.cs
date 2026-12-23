using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>仅计算本次预留和结算。只有持有执行权的进程能证明尚未派发，接管方必须保留原预留。</summary>
internal sealed class AgentBudget(AgentLimits limits, bool usesModel, decimal? maxRequestCost)
{
    // 步骤和总期限同时耗尽时，优先报告已经写满的轨迹。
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

    // 派发前先占用一次工具额度。进程退出后，接管人无法证明调用没有发生。
    internal static LoopState ReserveTool(LoopState state) => state with
    {
        Usage = state.Usage with
        {
            ToolCalls = state.Usage.ToolCalls + 1
        }
    };

    // 只有仍持有执行权并确认未调用的分支可以退回本次预留。
    internal static LoopState ReleaseTool(LoopState state) => state with
    {
        Usage = state.Usage with
        {
            ToolCalls = state.Usage.ToolCalls - 1
        }
    };

    // 重试沿用上一轮的决策额度，仍受单次决策尝试上限约束。
    internal AgentStopReason? CheckDecision(LoopState state)
    {
        if (state.Attempts == 0 && state.Usage.Decisions >= limits.MaxDecisions)
        {
            return AgentStopReason.DecisionLimitReached;
        }

        return state.Attempts >= limits.MaxAttemptsPerDecision ? AgentStopReason.ModelFailed : null;
    }

    // 脚本和必做步骤只占用决策额度。模型每次尝试都要另外预留一次请求及其费用上界。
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

    // 已领取但尚未调用时，按本轮动作退回请求或工具额度。已作出的决策仍计数。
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

    // 先确认发送，再核对用量。旧快照的发送总数为空时，不能从今天的回执推算过去的次数。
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
            // 回执互相矛盾，不能据此退款或继续执行提案。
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

        // 没有可信用量时不能退差额。实际费用高于报价时，记录超支并阻止下一次请求。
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