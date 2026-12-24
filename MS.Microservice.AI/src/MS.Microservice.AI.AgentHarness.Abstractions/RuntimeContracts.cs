using System.Collections.Immutable;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

/// <summary>由宿主从可信身份建立。租户、发起人和代理执行身份均不可由模型指定。</summary>
public sealed record AgentIdentity(string TenantId, string SubjectId, string AgentId);

public interface IAgentAuthorization
{
    /// <summary>判断当前身份能否在指定领域访问和执行任务。</summary>
    /// <remarks>审计、接手中断的写入和替他人查询结果都需要单独授权。</remarks>
    bool CanRun(AgentIdentity actor, string domain);

    /// <summary>判断当前用户能否看到或调用指定工具。</summary>
    /// <paramref name="argument"/> 为 null 时，只检查能否展示工具。有实际参数时，还要检查用户能否操作对应的资源。
    bool CanUse(AgentIdentity actor, string domain, string tool, string? argument);
}

/// <summary>允许用户查看过去的查询结果或写入记录，即使现在已不能调用原工具。未实现此接口时，仍按原工具和参数检查权限。</summary>
public interface IEvidenceAccess
{
    /// <summary>判断用户现在能否查看当时用该工具和参数取得的记录。</summary>
    /// <remarks>只要有一条记录不再允许查看，任务就不能继续执行，即使本轮不打算把它发给模型。</remarks>
    bool CanReadEvidence(AgentIdentity actor, string domain, string tool, string argument);
}

/// <summary>仅允许查证原操作。宿主必须核对处理人和请求的业务范围，不得据此代为下单。</summary>
public interface IReconciliationAccess
{
    /// <summary>判断核对人能否按原操作键查询这笔业务的结果。</summary>
    /// <remarks>允许查询并不意味着可以接手中断的任务、提交人工结论或重发原请求。</remarks>
    bool CanReconcile(AgentIdentity inspector, WriteRequest request);
}

/// <summary>核对人仅取得定位原操作所需的标识和进度。每次使用时都要重新授权。</summary>
public sealed record ReconciliationTicket(Guid RunId, Guid OperationId, long Version, RunStatus Status);

/// <summary>记录需要接手的任务、操作、版本和执行者。版本或执行者改变后，请重新获取票据。</summary>
public sealed record WriteRecoveryTicket(Guid RunId, Guid OperationId, long Version, Guid ExecutionId);

/// <summary>允许获授权的核对人在原执行者退出后接手，查清写入结果。仅有查询权限的人不能接手。</summary>
public interface IWriteRecoveryAccess : IReconciliationAccess
{
    /// <summary>判断核对人能否接手这次中断的操作。</summary>
    /// <remarks>即使允许接手，内核也会单独检查核对人是否有权查询原操作。</remarks>
    bool CanRecover(AgentIdentity inspector, WriteRequest request);

    /// <summary>根据宿主的退出记录，确认票据指定的执行者是否已停止。</summary>
    /// <remarks>如果只是请求超时，或只有调用方声称进程已退出，请返回 false。</remarks>
    bool HasStopped(WriteRecoveryTicket ticket);
}

/// <summary>校验器只检查已有数据。需要查询外部系统时，请注册独立工具。</summary>
public sealed partial record ToolContract(
    string Name,
    string Version,
    string Description,
    Func<string, bool> AcceptsInput,
    Func<string, bool> AcceptsOutput)
{
    /// <summary>从已验证的原文选出可交给模型的字段。缺少声明或转换失败时，内核停止发送。纯文本也要显式声明。</summary>
    public Func<string, string>? ModelValue
    {
        get; init;
    }

    /// <summary>查询参数默认不发给模型。确实需要区分多次查询时，只返回允许公开的标识。</summary>
    public Func<string, string>? ModelArgument
    {
        get; init;
    }
}

public abstract record AgentTool(ToolContract Contract);

public sealed record QueryTool(ToolContract Contract, IReadOnlyTool Handler, TimeSpan? Timeout = null) : AgentTool(Contract);

/// <summary>领域只根据当前事实提出必做动作。返回空值时交给正常决策源，所有提案都经过同一套检查。</summary>
public delegate AgentProposal? RequiredStep(AgentContext context);

/// <summary>所有限制由宿主给定。费用使用宿主报价的货币单位，运行中不能增加额度。</summary>
public sealed record AgentLimits(
    int MaxSteps,
    int MaxDecisions,
    int MaxRequests,
    int MaxToolCalls,
    TimeSpan Timeout,
    decimal? MaxCost = null,
    int MaxAttemptsPerDecision = 3);

/// <summary>记录本次任务已用和预留的额度。</summary>
/// <remarks>例如，模型不支持指定格式，换一种格式重试后成功。这次决策共发出两个请求，Decisions 加 1，Requests 加 2。</remarks>
/// <param name="Decisions">决策次数，包括脚本决定的动作和业务规定的必做步骤。重试不会重复计数。</param>
/// <param name="Requests">已计入预算的模型请求数，包括暂时无法确认是否发出的请求。</param>
/// <param name="ToolCalls">查询、复核目标和写入占用的工具调用次数。只有确定没调用时才会退回。</param>
/// <param name="Tokens">根据可信用量记录累计的 token 数。</param>
/// <param name="Cost">已结算的费用与仍在预留的金额之和。没有配置单价时，不能用这个值推算账单。</param>
/// <param name="UnreportedRequests">尚未拿到可信 token 用量的请求数，包括无法确认是否发出的请求。</param>
public sealed record AgentUsage(
    int Decisions = 0,
    int Requests = 0,
    int ToolCalls = 0,
    long Tokens = 0,
    decimal Cost = 0,
    int UnreportedRequests = 0)
{
    /// <summary>已确认发给模型的请求数。旧快照未记录这个数时，值为 null。</summary>
    public int? SentRequests
    {
        get; init;
    }

    /// <summary>已占用额度、还不能确定是否发出的请求数。</summary>
    /// <remarks>进程退出后，这些请求仍按单次最高费用预留金额。若旧快照缺少发送次数，此值也为 null。</remarks>
    public int? ReservedRequests => Requests - SentRequests;
}

public enum ModelFailure
{
    UnsupportedFormat = 1,
    Transient,
    InvalidOutput,
    Permanent,

    /// <summary>仅用于本地确定尚未发送的长度错误。提供商返回的超限错误仍算一次发送。</summary>
    InputTooLarge,

    /// <summary>已收到 token 用量，但无法按当前单价算出总费用。</summary>
    InvalidUsage
}

public enum ModelFormat
{
    Schema,
    Json,
    Text
}

public sealed record ModelAttemptStep(int Number, ModelFailure Failure, ModelFormat Format) : AgentStep(Number);

public sealed record ModelInput(AgentContext Context, ImmutableArray<ToolDescription> Tools, ModelFormat Format);

public sealed record ToolDescription(string Name, string Description, string Action = "read")
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? ArgumentSchema
    {
        get; init;
    }
}

public sealed record ModelReply(
    AgentProposal? Proposal,
    ModelFailure? Failure = null,
    int? Tokens = null,
    decimal? Cost = null)
{
    /// <summary>记录网关能否确认请求已经发出。</summary>
    /// <remarks>收到服务端响应时填 true，确定请求没有发出时填 false。连接中断且无法判断时留空。
    /// 旧网关即使没填此项，返回的提案、用量或费用也可以证明请求已发出。仅凭错误类型无法判断。</remarks>
    public bool? WasSent
    {
        get; init;
    }
}

/// <summary>每次调用最多发送一次请求，重试和格式降级由内核决定。</summary>
public interface IModelGateway
{
    string Route
    {
        get;
    }

    /// <summary>无法给出单次费用上界时返回空值。此类路由不能用于设有硬费用上限的任务。</summary>
    decimal? MaxRequestCost
    {
        get;
    }

    /// <summary>按指定格式请求一次模型，返回它建议的动作或失败原因，以及能确认的用量。</summary>
    /// <remarks>请关闭自动重试和重定向，让内核逐次检查预算。取消或断连后仍可能计费。
    /// 只有确定请求尚未发出，才能报告本地输入超限或将 <see cref="ModelReply.WasSent"/> 设为 false。</remarks>
    ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken);
}
