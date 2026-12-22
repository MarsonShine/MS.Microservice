namespace MS.Microservice.AI.AgentHarness.Abstractions;

public enum ApprovalChoice
{
    Decline = 1,
    Approve
}

public enum TargetVerdict
{
    Blocked,
    Current,
    Changed
}

/// <summary>审批人资格由宿主实时判断。目标检查只读，真正提交时下游仍要按冻结版本做条件写入。</summary>
public interface IApprovalGate
{
    bool CanApprove(AgentIdentity reviewer, WriteRequest request);

    /// <summary>目标变化且允许重新申请时返回 Changed。超过硬限制或无法可靠核实时返回 Blocked。</summary>
    ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token);
}

public sealed record ApprovalTool(
    ToolContract Contract,
    IWriteHandler Handler,
    WritePolicy Policy,
    IApprovalGate Gate,
    TimeSpan ValidFor) : MutationTool(Contract, Handler, Policy);

/// <summary>审批页展示 Request.Plan.Preview 和冻结的目标、版本及参数。提交决定时原样传回，服务端会再次核对。</summary>
public sealed record ApprovalPreview(
    long Version,
    Guid ApprovalId,
    WriteRequest Request,
    string RequestDigest,
    DateTimeOffset ExpiresAt);

/// <summary>宿主保存的决定和实际使用时间。核对外部结果不会重新激活已经使用过的批准。</summary>
public sealed record ApprovalRecord(
    Guid ApprovalId,
    string RequestDigest,
    DateTimeOffset ExpiresAt,
    AgentIdentity? Reviewer = null,
    ApprovalChoice? Choice = null,
    DateTimeOffset? DecidedAt = null,
    DateTimeOffset? ConsumedAt = null);

public sealed record ApprovalResult(long Version, RunStatus Status, ApprovalChoice? Choice, AgentStopReason? Reason);

/// <summary>目标已经变化。旧证据仍可回放，但必须重新查询并申请审批。</summary>
public sealed record TargetChangedStep(int Number, Guid OperationId) : AgentStep(Number);
