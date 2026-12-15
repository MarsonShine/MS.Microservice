namespace MS.Microservice.Tasks;

/// <summary>Public status fields without the job payload, owner scope, or execution token.</summary>
public interface IJobStatus
{
    Guid JobId
    {
        get;
    }
    string HandlerName
    {
        get;
    }
    int HandlerVersion
    {
        get;
    }
    string Queue
    {
        get;
    }
    int MaximumAttempts
    {
        get;
    }
    JobState State
    {
        get;
    }
    int AttemptCount
    {
        get;
    }
    int Progress
    {
        get;
    }
    string? ProgressMessage
    {
        get;
    }
    bool CancellationRequested
    {
        get;
    }
    DateTimeOffset CreatedAtUtc
    {
        get;
    }
    DateTimeOffset UpdatedAtUtc
    {
        get;
    }
    DateTimeOffset NextRunAtUtc
    {
        get;
    }
    DateTimeOffset? FinishedAtUtc
    {
        get;
    }
    string? ErrorCode
    {
        get;
    }
    string? ResultReference
    {
        get;
    }
}

/// <summary>Optional scope-bound reads for stores that can select status fields before materializing jobs.</summary>
public interface IJobStatusReader
{
    /// <summary>Returns the same scoped, state-filtered window and ordering as IJobStore.ListAsync.</summary>
    Task<IReadOnlyList<IJobStatus>> ListStatusAsync(string scope, JobState? state = null, int take = 50,
        CancellationToken cancellationToken = default);
    /// <summary>Returns null if the job does not exist in the supplied scope.</summary>
    Task<IJobStatus?> GetStatusAsync(string scope, Guid jobId, CancellationToken cancellationToken = default);
    /// <summary>Checks whether this scope contains the job, without loading its status or payload.</summary>
    Task<bool> ExistsAsync(string scope, Guid jobId, CancellationToken cancellationToken = default);
}
