using System.Collections.Frozen;
using System.Collections.Immutable;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

/// <summary>宿主在启动时装配领域能力。变更提示词、策略、工具或验收规则时应同时更新版本。</summary>
public sealed class AgentDefinition
{
    public string Domain
    {
        get;
    }
    public string Version
    {
        get;
    }
    public AgentLimits Limits
    {
        get;
    }

    /// <summary>配置后须按原版本加载输入。资料缺失或内容变化时抛出 InvalidOperationException，恢复原文后可沿用原进度。</summary>
    public InputLoader? LoadInput
    {
        get; init;
    }

    /// <summary>从当前有权使用的证据中选出本轮模型所需的步号。只能选择原步骤，不能替换内容或重编号。</summary>
    public Func<AgentContext, IEnumerable<int>>? SelectEvidence
    {
        get; init;
    }

    /// <summary>限制序列化后的模型输入字符数。超限时保留完整证据并停止发送，网关仍需检查最后的请求长度。</summary>
    public int? MaxContextCharacters
    {
        get;
        init => field = value is <= 0 ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    }

    internal IGoalVerifier Verifier
    {
        get;
    }
    internal IAgentAuthorization Authorization
    {
        get;
    }
    internal IDecisionSource? Script
    {
        get;
    }
    internal IModelGateway? Model
    {
        get;
    }
    internal RequiredStep? Required
    {
        get;
    }
    internal IResultReview? ResultReview
    {
        get;
    }
    internal FrozenDictionary<string, AgentTool> Tools
    {
        get;
    }

    /// <summary>为一类任务配置工具、权限、预算和验收规则。</summary>
    /// <remarks>脚本和模型网关只能选一个，工具名称不能重复。若限制模型费用，网关必须给出每次请求可能花费的最高金额。</remarks>
    public AgentDefinition(
        string domain,
        string version,
        AgentLimits limits,
        IAgentAuthorization authorization,
        IGoalVerifier verifier,
        IEnumerable<AgentTool> tools,
        IDecisionSource? script = null,
        IModelGateway? model = null,
        IResultReview? resultReview = null,
        RequiredStep? requiredStep = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(limits);
        if ((script is null) == (model is null))
        {
            throw new ArgumentException("请选择一个决策源：脚本或模型。");
        }

        if (limits.MaxSteps <= 0 || limits.MaxDecisions <= 0 || limits.MaxRequests < 0 ||
            limits.MaxToolCalls < 0 || limits.MaxAttemptsPerDecision <= 0 || limits.MaxCost < 0 ||
            (limits.Timeout != Timeout.InfiniteTimeSpan && (limits.Timeout <= TimeSpan.Zero ||
                limits.Timeout.TotalMilliseconds > uint.MaxValue - 1)))
        {
            throw new ArgumentOutOfRangeException(nameof(limits));
        }

        if (model?.MaxRequestCost < 0 || (limits.MaxCost.HasValue && model is { MaxRequestCost: null }))
        {
            throw new ArgumentException("设置费用上限时，模型路由必须提供可信的单次费用上界。", nameof(model));
        }

        Domain = domain;
        Version = version;
        Limits = limits;
        Authorization = authorization;
        Verifier = verifier;
        Script = script;
        Model = model;
        ResultReview = resultReview;
        Required = requiredStep;
        var registrations = tools.ToDictionary(tool => tool.Contract.Name, StringComparer.Ordinal);
        foreach (var (name, tool) in registrations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(tool.Contract.Version);
            ArgumentNullException.ThrowIfNull(tool.Contract.AcceptsInput);
            ArgumentNullException.ThrowIfNull(tool.Contract.AcceptsOutput);
            if (tool is MutationTool write && write is SafeWriteTool or ApprovalTool)
            {
                ArgumentNullException.ThrowIfNull(write.Handler);
                if (write is ApprovalTool approval && (approval.Gate is null || approval.ValidFor <= TimeSpan.Zero))
                {
                    throw new ArgumentException("高风险工具必须指定审批规则和有效期。", nameof(tools));
                }

                var policy = write.Policy;
                if (policy is null || policy.MaxLookups < 0 || policy.IdempotencyWindow < TimeSpan.Zero ||
                    (write is SafeWriteTool && policy.IdempotencyWindow == TimeSpan.Zero) ||
                    policy.LookupWindow < TimeSpan.Zero || policy.Timeout <= TimeSpan.Zero ||
                    policy.Timeout.TotalMilliseconds > uint.MaxValue - 1)
                {
                    throw new ArgumentException("请为写入配置有效的幂等期限、核对期限和调用上限。", nameof(tools));
                }
            }
            else if (tool is not QueryTool query || query.Handler.Name != name)
            {
                throw new ArgumentException("工具名称须与处理器一致。", nameof(tools));
            }
            else if (query.Timeout is { } timeout && (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1))
            {
                throw new ArgumentOutOfRangeException(nameof(tools), "查询超时时间必须为有效的正数。");
            }
        }

        Tools = registrations.ToFrozenDictionary(StringComparer.Ordinal);
        toolNames = [.. registrations.Keys];
    }

    private readonly ImmutableArray<string> toolNames;

    // 空列表表示用户看不到任何工具，仍可根据已有资料作答。default 表示权限检查失败，不能继续决策。
    internal ImmutableArray<string> VisibleTools(AgentIdentity actor)
    {
        try
        {
            return [.. toolNames.Where(name => Authorization.CanUse(actor, Domain, name, null))];
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return default;
        }
    }

    // 这里只处理权限检查本身的异常，避免把存储或工具故障误报成授权失败。
    internal static AgentStopReason? CheckAccess(Func<bool> authorize)
    {
        try
        {
            return authorize() ? null : AgentStopReason.AccessDenied;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return AgentStopReason.AuthorizationFailed;
        }
    }

    // 有些用户仍能查看历史订单，但已不能下单。未单独配置历史记录的查看权限时，仍按原工具和参数检查。
    internal bool CanReadEvidence(AgentIdentity actor, string tool, string argument) =>
        Authorization is IEvidenceAccess access
            ? access.CanReadEvidence(actor, Domain, tool, argument)
            : Authorization.CanUse(actor, Domain, tool, null) && Authorization.CanUse(actor, Domain, tool, argument);

    internal static bool Accepts(Func<string, bool> check, string value)
    {
        try
        {
            return check(value);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 校验器可能直接解析业务数据。解析失败时，不能把原文或异常消息当成可用证据。
            return false;
        }
    }

    // 必做步骤会先写入快照。这里要排除无法保存的提案，否则下次就读不回这次任务了。
    // 答案没有初始化证据列表时，按缺少引用处理，让提交方有机会补上证据。
    internal static AgentProposal? ForStorage(AgentProposal? proposal) => proposal switch
    {
        SubmitAnswer { EvidenceSteps.IsDefault: true } answer => new SubmitAnswer(answer.Answer, []),
        SubmitAnswer or ReadTool or WriteTool or RequestHelp => proposal,
        _ => null
    };

    // 同一份 JSON 可能有不同的字段顺序。先统一写法，确保权限检查、重复判断和工具调用使用同一份参数。
    internal AgentProposal Normalize(AgentProposal proposal) => proposal switch
    {
        ReadTool read => new ReadTool(read.ToolName, NormalizeArgument(read.ToolName, read.Query)),
        WriteTool write => new WriteTool(write.ToolName, NormalizeArgument(write.ToolName, write.Argument)),
        _ => proposal
    };

    private string NormalizeArgument(string name, string value) =>
        !string.IsNullOrWhiteSpace(name) && Tools.TryGetValue(name, out var tool)
            ? tool.Contract.NormalizeArgument(value) : value;

    internal AgentStopReason? CheckRead(AgentIdentity actor, ReadTool request) =>
        CheckTool<QueryTool>(actor, request.ToolName, request.Query);

    internal AgentStopReason? CheckWrite(AgentIdentity actor, WriteTool request) =>
        CheckTool<MutationTool>(actor, request.ToolName, request.Argument);

    // 能看到工具名，不代表能用它查询任意资源。还要用实际参数再检查一次权限。
    private AgentStopReason? CheckTool<TTool>(AgentIdentity actor, string name, string argument)
        where TTool : AgentTool
    {
        if (string.IsNullOrWhiteSpace(name) || !Tools.TryGetValue(name, out var tool) ||
            tool is not TTool || argument is null || !Accepts(tool.Contract.AcceptsInput, argument))
        {
            return AgentStopReason.InvalidProposal;
        }

        return CheckAccess(() => Authorization.CanUse(actor, Domain, name, null) &&
            Authorization.CanUse(actor, Domain, name, argument));
    }
}
