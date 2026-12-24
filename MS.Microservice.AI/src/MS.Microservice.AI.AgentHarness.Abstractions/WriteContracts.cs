using System.Security.Cryptography;
using System.Text.Json;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

/// <summary>模型只能提交工具名和业务参数。操作标识、执行身份和原始请求由内核与领域共同确定。</summary>
public sealed record WriteTool(string ToolName, string Argument) : AgentProposal;

/// <summary>领域依据当前证据生成。Intent 标识同一运行中的业务意图，重复申请须产生相同的目标、版本和载荷。</summary>
public sealed record WritePlan(string Intent, string Target, string TargetVersion, string Payload, string Preview);

/// <summary>每笔写入只生成一个请求。重试写入或查询结果时，始终使用原来的 OperationId 和请求内容。</summary>
public sealed record WriteRequest(
    Guid OperationId,
    Guid RunId,
    RunKey Scope,
    string Tool,
    string ToolVersion,
    string Argument,
    WritePlan Plan,
    DateTimeOffset CreatedAt)
{
    /// <summary>用于比对回执与原请求。适配器仍需独立核实下游记录的来源和内容。</summary>
    public string Digest() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
}

public enum WriteOutcome
{
    Unknown,
    Confirmed,
    Rejected,
    Pending,
    NotApplied,

    /// <summary>下游在条件写入时发现目标版本已变化，并能确认这次请求没有生效。</summary>
    TargetChanged
}

/// <summary>只有下游能证明原请求未生效、且不会稍后生效时，核对接口才可返回 NotApplied。普通查询未命中应返回 Unknown。</summary>
public sealed record WriteReceipt(
    Guid OperationId,
    string RequestDigest,
    WriteOutcome Outcome,
    string? Value = null,
    DateTimeOffset? CheckAfter = null);

/// <summary>准备请求和核实回执时只能使用已有资料。执行写入和查询结果时，每次最多调用一次外部服务，不能自行重试。</summary>
public interface IWriteHandler
{
    /// <summary>根据当前证据确定写入目标和内容。证据不足时返回空值，准备期间不能修改业务数据。</summary>
    WritePlan? Prepare(AgentContext context, string argument);

    /// <summary>按原操作键提交一次。取消或超时后，下游可能已经受理，不能据此认定写入失败或换键再发。</summary>
    ValueTask<WriteReceipt> ExecuteAsync(WriteRequest request, CancellationToken token);

    /// <summary>只查询原操作的结果。查不到记录时，除非能排除延迟生效，否则返回 Unknown。</summary>
    ValueTask<WriteReceipt> LookupAsync(WriteRequest request, CancellationToken token);

    /// <summary>核对回执与原请求是否一致，例如订单金额是否与审批时的报价相符。</summary>
    bool Matches(WriteRequest request, string value);
}

/// <summary>幂等保证与结果查询可能在不同时间过期。核对另有次数和单次超时限制，不占用已耗尽的决策额度。</summary>
public sealed record WritePolicy(TimeSpan IdempotencyWindow, TimeSpan LookupWindow, TimeSpan Timeout, int MaxLookups = 3);

public abstract record MutationTool(ToolContract Contract, IWriteHandler Handler, WritePolicy Policy) : AgentTool(Contract);

public sealed record SafeWriteTool(ToolContract Contract, IWriteHandler Handler, WritePolicy Policy)
    : MutationTool(Contract, Handler, Policy);

/// <summary>单独授予核实结果的权限。人工核实只能说明外部事实，不能授权重新发送请求。</summary>
public interface IResultReview
{
    /// <summary>判断处理人能否为这笔业务提交人工核实结果。</summary>
    /// <remarks>即使处理人有权限，宿主仍须核实凭据的来源和真实性。</remarks>
    bool CanReview(AgentIdentity reviewer, WriteRequest request);
}

public enum WriteStatus
{
    Ready,
    Sending,
    Pending,
    Uncertain,
    Confirmed,
    Rejected,
    WaitingApproval,
    Approved,
    Superseded
}

public sealed record ManualReview(AgentIdentity Reviewer, string EvidenceReference, DateTimeOffset At);

/// <summary>宿主可以查看冻结的原请求和恢复进度。模型只接收已经验证的 WriteObservation。</summary>
public sealed record WriteAction(
    WriteRequest Request,
    WriteStatus Status,
    DateTimeOffset RetryUntil,
    DateTimeOffset LookupUntil,
    int Attempts = 0,
    int Lookups = 0,
    DateTimeOffset? CheckAfter = null,
    ManualReview? Review = null,
    ApprovalRecord? Approval = null);

/// <summary>验收器可凭审批编号把已确认的写入追溯到原决定。普通写入没有审批编号。</summary>
public sealed record WriteObservation(int Number, Guid OperationId, string Tool, string ToolVersion,
    string Value, Guid? ApprovalId = null) : AgentStep(Number);
