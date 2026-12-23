using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace MS.Microservice.AI.AgentHarness.Abstractions;

/// <summary>请求键只在同一领域、租户、发起人和代理身份下去重。存储使用固定长度的键，避免把用户输入当作文件路径。</summary>
public sealed record RunKey(string Domain, AgentIdentity Actor, string RequestId)
{
    public string StorageId() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)));
}

public enum RunStatus
{
    Running,
    Executing,
    Paused,
    Incompatible,
    Succeeded,
    Failed,
    Cancelled,
    WaitingExternal,
    NeedsReconciliation,
    WaitingApproval
}

public enum RunEventKind
{
    Started,
    Reserved,
    Recorded,
    Stopped,
    PauseRequested,
    Resumed,
    CancelRequested,
    Interrupted,
    Prepared,
    WriteReserved,
    WriteRecorded,
    LookupReserved,
    LookupRecorded,
    Reviewed,
    ApprovalRequested,
    ApprovalDecided,
    ApprovalExpired,
    TargetReserved,
    TargetRecorded
}

/// <summary>日志只记录执行摘要。目标、工具参数和观察内容保存在有访问限制的运行快照中。</summary>
public sealed record RunEvent(
    long Version,
    Guid RunId,
    DateTimeOffset At,
    RunEventKind Kind,
    RunStatus Status,
    string DefinitionVersion,
    string? Route,
    int Step,
    Guid? ExecutionId,
    string? Tool,
    string? ToolVersion,
    AgentUsage Usage,
    AgentStopReason? Reason,
    TimeSpan? Elapsed,
    ImmutableArray<int> Evidence,
    Guid? OperationId = null,
    WriteStatus? WriteStatus = null,
    int Attempt = 0,
    int Lookup = 0,
    Guid? ApprovalId = null,
    ApprovalChoice? ApprovalChoice = null)
{
    /// <summary>说明 Evidence 是否为本次验收最终采纳的引用。旧事件缺少此标记，可能含有未经核实的候选步号。</summary>
    public bool? EvidenceAccepted
    {
        get; init;
    }

    /// <summary>说明本次查证是否已调用处理器。空值表示仅领取、没有派发结论或事件来自旧版本。</summary>
    /// <remarks>即使为 true，也须从回执判断业务结果。按执行标识关联领取和完成事件。</remarks>
    public bool? LookupDispatched
    {
        get; init;
    }

    /// <summary>只有专用审计入口会返回此项。旧事件没有保存决定人的信息，空值表示未知。</summary>
    public DecisionAudit? Audit
    {
        get; init;
    }
}

/// <summary>责任人和凭据只保留可比对的指纹。时间、规则版本和操作编号沿用所在事件的字段。</summary>
public sealed record DecisionAudit(string SubjectReference, bool Authorized, string? EvidenceReference)
{
    /// <summary>审计员可用可信身份和原凭据编号重新计算引用，核对是否为同一项决定。</summary>
    public static DecisionAudit Create(string domain, AgentIdentity subject, bool authorized, string? evidence = null)
    {
        var person = new RunKey(domain, subject, "subject").StorageId();
        var reference = evidence is null ? null : new RunKey(domain, subject, "evidence/" + evidence).StorageId();
        return new DecisionAudit(person, authorized, reference);
    }
}

/// <summary>查看脱敏审计事件需要独立授权。快照过期后仍按原发起人的运行范围判断。</summary>
public interface IAuditAccess
{
    bool CanReadAudit(AgentIdentity auditor, RunKey scope);
}

/// <summary>存储层原样保存内核生成的私有数据。业务接口只应返回经过授权的 RunSnapshot。</summary>
public sealed record StoredRun(long Version, string Payload, DateTimeOffset? ExpiresAt);

/// <summary>版本从 1 开始。创建时预期版本为 0。只有快照、用量、执行归属和事件都提交成功，才允许执行下一步。</summary>
public interface IRunStore
{
    /// <summary>读取最后提交的私有快照。未创建或已清理时返回空，仍有快照时由内核检查保留期。</summary>
    ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token);

    /// <summary>按预期版本原子提交下一版快照和同版本事件。版本冲突时返回 false，调用方须重读后再决定下一步。</summary>
    ValueTask<bool> TryCommitAsync(RunKey key, long expectedVersion, StoredRun next, RunEvent entry, CancellationToken token);

    /// <summary>按版本升序读取事件，包含指定的上界。回放时传入已读快照的版本，避免混入后续变更。</summary>
    ValueTask<ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key, long throughVersion, CancellationToken token);
}

/// <summary>同一运行的每次变更都会递增 Version。宿主发出控制命令时，应传回用户实际看过的版本。</summary>
public sealed record RunSnapshot(
    Guid RunId,
    long Version,
    string Goal,
    string InputVersion,
    string DefinitionVersion,
    RunStatus Status,
    AgentStopReason? Reason,
    DateTimeOffset Deadline,
    AgentLimits Limits,
    AgentUsage Usage,
    Guid? ExecutionId,
    ImmutableArray<AgentStep> Steps,
    bool PauseRequested,
    bool CancelRequested,
    ImmutableArray<WriteAction> Actions)
{
    public SubmitAnswer? Answer => Status == RunStatus.Succeeded
        && Steps.LastOrDefault() is DecisionStep { Proposal: SubmitAnswer answer } ? answer : null;
}

public sealed record RunReplay(RunSnapshot Snapshot, ImmutableArray<RunEvent> Events);
