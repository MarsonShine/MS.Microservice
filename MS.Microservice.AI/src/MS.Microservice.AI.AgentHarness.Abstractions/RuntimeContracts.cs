using System.Collections.Immutable;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

/// <summary>由宿主从可信身份建立。租户、发起人和代理执行身份均不可由模型指定。</summary>
public sealed record AgentIdentity(string TenantId, string SubjectId, string AgentId);

public interface IAgentAuthorization
{
    /// <summary>判断当前身份能否访问并推进本领域的普通运行。审计、接管和代查另行授权。</summary>
    bool CanRun(AgentIdentity actor, string domain);

    /// <summary>判断能否使用工具。argument 为 null 时只检查展示权限，派发前再按规范化后的实际参数授权。</summary>
    bool CanUse(AgentIdentity actor, string domain, string tool, string? argument);
}

/// <summary>读取已有事实与再次执行工具可以分开授权。未实现时，按原工具和参数检查执行权限。</summary>
public interface IEvidenceAccess
{
    /// <summary>按原工具和参数核对历史事实的读权。任一事实失权都会阻止普通推进，即使模型本轮不会看到它。</summary>
    bool CanReadEvidence(AgentIdentity actor, string domain, string tool, string argument);
}

/// <summary>仅允许查证原操作。宿主必须核对处理人和请求的业务范围，不得据此代为下单。</summary>
public interface IReconciliationAccess
{
    /// <summary>核对处理人是否有权按原请求查询结果。通过此检查不会授予接管、核实或重发权限。</summary>
    bool CanReconcile(AgentIdentity inspector, WriteRequest request);
}

/// <summary>核对人仅取得定位原操作所需的标识和进度。每次使用时都要重新授权。</summary>
public sealed record ReconciliationTicket(Guid RunId, Guid OperationId, long Version, RunStatus Status);

/// <summary>标识一次仍被占用的写入或查证。版本或执行者变化后须重新取得票据。</summary>
public sealed record WriteRecoveryTicket(Guid RunId, Guid OperationId, long Version, Guid ExecutionId);

/// <summary>由宿主单独授权解除未决写入的占用。普通核对人默认无权接管。</summary>
public interface IWriteRecoveryAccess : IReconciliationAccess
{
    /// <summary>判断处理人能否解除这笔写入或查证的占用。内核还会检查原操作的核对权。</summary>
    bool CanRecover(AgentIdentity inspector, WriteRequest request);

    /// <summary>根据可信的退出记录确认票据中的执行者已停止。仅凭超时或调用方声明不能返回 true。</summary>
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

/// <summary>一次逻辑决策可能因格式降级或瞬时故障发起多次请求。失败的尝试也占用额度。</summary>
/// <param name="Decisions">逻辑决策数，包含脚本和必做步骤。同一决策内的重试不重复计数。</param>
/// <param name="Requests">已占用的请求额度，包括已确认发送和发送情况不明的尝试。</param>
/// <param name="ToolCalls">为查询、目标复核及写入等动作占用的工具次数。确认未调用时才退回。</param>
/// <param name="Tokens">已收到可信用量的 token 总数。</param>
/// <param name="Cost">已结算金额加上尚未结算的预留。未提供价格的路由无法据此推算账单。</param>
/// <param name="UnreportedRequests">未取得可信 token 用量的请求数，包含发送情况不明的尝试。</param>
public sealed record AgentUsage(
    int Decisions = 0,
    int Requests = 0,
    int ToolCalls = 0,
    long Tokens = 0,
    decimal Cost = 0,
    int UnreportedRequests = 0)
{
    /// <summary>有发送确认的次数。旧快照未区分发送与预留时保留空值。</summary>
    public int? SentRequests
    {
        get; init;
    }

    /// <summary>尚不能确认是否已发送的次数。调用方退出时，这部分仍占用请求额度和费用上界。</summary>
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

    /// <summary>已收到用量，但按当前单价无法计算费用。</summary>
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
    /// <summary>标明本次请求是否已发出。仅在派发前就能确定失败时填 false，无法判断时留空。</summary>
    /// <remarks>旧网关返回的提案或用量也能确认发送。单独的错误类别不能证明已发送。</remarks>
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

    /// <summary>按当前格式发送一次已授权的模型输入，返回候选动作或失败原因及可确认的用量。</summary>
    /// <remarks>关闭自动重试和重定向。取消或断连后仍可能计费，不能凭异常退回额度。
    /// 仅在确定未发送时报告本地输入超限，或将 <see cref="ModelReply.WasSent"/> 设为 false。</remarks>
    ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken);
}
