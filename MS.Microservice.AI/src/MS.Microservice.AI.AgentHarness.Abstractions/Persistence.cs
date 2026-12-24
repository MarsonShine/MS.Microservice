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
    /// <summary>仅当此值为 true 时，才能把 Evidence 中的步号当作最终答案的依据。旧事件没有该标记，可能还保留着被驳回的引用。</summary>
    public bool? EvidenceAccepted
    {
        get; init;
    }

    /// <summary>记录本次查询是否已经调用写入工具的 LookupAsync 方法。</summary>
    /// <remarks>用 ExecutionId 找到对应的完成事件。false 表示确定没有调用，null 表示这条事件无法说明是否调用。
    /// 即使值为 true，也要看回执才能判断原写入是否成功。</remarks>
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
/// <remarks>WorkflowVersion 标识工作流定义。Checkpoint 只在等待外部回复时存在，必须和同一版本的快照及事件一起提交或清除。</remarks>
public sealed record StoredRun(long Version, string Payload, DateTimeOffset? ExpiresAt,
    string? WorkflowVersion, string? Checkpoint);

/// <summary>同时保存任务快照和事件，确保其他进程能看到同一版本的进度、用量和执行者。</summary>
public interface IRunStore
{
    /// <summary>读取最近一次成功保存的快照，任务尚未创建或快照已清理时返回 <see langword="null"/>。</summary>
    /// <remarks>快照可能已过期但尚未清理，内核还会检查过期时间。</remarks>
    ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token);

    /// <summary>在当前版本与预期一致时，将新快照和对应事件一起提交。</summary>
    /// <remarks>新建任务时传入版本 0，首次提交后版本为 1。返回 false 表示版本冲突，请先重读进度再决定下一步。</remarks>
    ValueTask<bool> TryCommitAsync(RunKey key, long expectedVersion, StoredRun next, RunEvent entry, CancellationToken token);

    /// <summary>按版本从小到大读取事件，直到指定版本（含该版本）。</summary>
    /// <remarks>回放时请传入刚读到的快照版本，避免把之后发生的事也算进去。</remarks>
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
