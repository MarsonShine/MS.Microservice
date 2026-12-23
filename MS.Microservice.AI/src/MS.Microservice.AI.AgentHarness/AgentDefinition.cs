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

    internal ImmutableArray<string> VisibleTools(AgentIdentity actor) =>
        [.. toolNames.Where(name => Authorization.CanUse(actor, Domain, name, null))];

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

    private AgentStopReason? CheckTool<TTool>(AgentIdentity actor, string name, string argument)
        where TTool : AgentTool
    {
        if (string.IsNullOrWhiteSpace(name) || !Tools.TryGetValue(name, out var tool) ||
            tool is not TTool || argument is null || !Accepts(tool.Contract.AcceptsInput, argument))
        {
            return AgentStopReason.InvalidProposal;
        }

        return Authorization.CanUse(actor, Domain, name, null) && Authorization.CanUse(actor, Domain, name, argument)
            ? null
            : AgentStopReason.AccessDenied;
    }
}
