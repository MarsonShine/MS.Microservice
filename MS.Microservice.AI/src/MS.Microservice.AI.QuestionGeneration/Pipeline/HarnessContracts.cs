using MS.Microservice.AI.QuestionGeneration.Contracts;

namespace MS.Microservice.AI.QuestionGeneration.Pipeline;

public enum QuestionGenerationStopReason
{
    Accepted = 1,
    Ineligible = 2,
    DraftFailed = 3,
    ReviewFailed = 4,
    RepairFailed = 5,
    ModelRefusal = 6,
    InvalidStructuredOutput = 7,
    ValidationFailed = 8,
    ReviewRejected = 9,
    RepairExhausted = 10,
    NoProgress = 11,
    BudgetExceeded = 12,
    DuplicateDetected = 13,
}

public enum QuestionGenerationAttemptStage
{
    Draft = 1,
    Review = 2,
    Repair = 3,
}

public sealed record QuestionGenerationInvocation(
    int Sequence,
    QuestionGenerationAttemptStage Stage,
    int RepairAttempt,
    string InvocationId);

public sealed record QuestionGenerationAttempt(
    int Sequence,
    QuestionGenerationAttemptStage Stage,
    int RepairAttempt,
    QuestionModelCallMetadata Metadata,
    QuestionModelFailure? Failure,
    QuestionCandidate? InputCandidate = null,
    QuestionCandidate? OutputCandidate = null,
    QuestionValidationResult? Validation = null,
    QuestionEvaluation? Evaluation = null,
    IReadOnlyList<QuestionValidationIssue>? Issues = null);

/// <summary>观察模型调用开始和结果记录。两个回调都由出题流程等待，回调异常会中断流程。</summary>
public interface IGenerationAttemptObserver
{
    ValueTask OnInvocationStartingAsync(
        QuestionGenerationInvocation invocation,
        CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    ValueTask OnAttemptRecordedAsync(
        QuestionGenerationAttempt attempt,
        CancellationToken cancellationToken);
}

/// <summary>限制一次出题的模型调用次数、修复轮次、格式重试、Token 用量和可选费用。</summary>
/// <remarks>调用前检查剩余预算，返回后按模型元数据累计用量。单次调用可能使累计用量超过上限。</remarks>
public sealed record QuestionGenerationBudget
{
    public QuestionGenerationBudget(
        int maxRepairAttempts = 2,
        int maxModelCalls = 7,
        int maxTotalTokens = 30_000,
        decimal? maxEstimatedCost = null,
        int maxFormatRetriesPerStage = 1)
    {
        if (maxRepairAttempts is < 0 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRepairAttempts));
        }

        if (maxModelCalls <= 0 || maxTotalTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxModelCalls), "Call and token budgets must be positive.");
        }

        if (maxEstimatedCost is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEstimatedCost));
        }

        if (maxFormatRetriesPerStage is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFormatRetriesPerStage));
        }

        MaxRepairAttempts = maxRepairAttempts;
        MaxModelCalls = maxModelCalls;
        MaxTotalTokens = maxTotalTokens;
        MaxEstimatedCost = maxEstimatedCost;
        MaxFormatRetriesPerStage = maxFormatRetriesPerStage;
    }

    public int MaxRepairAttempts
    {
        get;
    }

    public int MaxModelCalls
    {
        get;
    }

    public int MaxTotalTokens
    {
        get;
    }

    public decimal? MaxEstimatedCost
    {
        get;
    }

    public int MaxFormatRetriesPerStage
    {
        get;
    }

    public static QuestionGenerationBudget Balanced { get; } = new();
}

/// <summary>记录停止原因和每次模型尝试。失败结果也可能保留候选题目，采纳前应检查 <c>Accepted</c>。</summary>
public sealed record QuestionGenerationResult
{
    public required QuestionBlueprint Blueprint
    {
        get; init;
    }

    public required QuestionGenerationStopReason StopReason
    {
        get; init;
    }

    public bool Accepted => StopReason == QuestionGenerationStopReason.Accepted;

    public QuestionCandidate? Candidate
    {
        get; init;
    }

    public QuestionValidationResult? Validation
    {
        get; init;
    }

    public QuestionEvaluation? Evaluation
    {
        get; init;
    }

    public IReadOnlyList<QuestionValidationIssue> Issues { get; init; } = [];

    public IReadOnlyList<QuestionGenerationAttempt> Attempts { get; init; } = [];

    public int RepairAttempts
    {
        get; init;
    }

    public int ModelCalls
    {
        get; init;
    }

    public int TotalTokens
    {
        get; init;
    }

    public decimal TotalEstimatedCost
    {
        get; init;
    }
}

/// <summary>根据蓝图和上下文生成一道题目，供调用方决定是否将结果加入本批去重记录。</summary>
public interface IQuestionGenerationHarness
{
    /// <summary>生成题目并返回处理结果。省略预算时使用 <see cref="QuestionGenerationBudget.Balanced"/>。</summary>
    Task<QuestionGenerationResult> GenerateAsync(
        QuestionContextSnapshot context,
        QuestionBlueprint blueprint,
        QuestionGenerationBudget? budget = null,
        CancellationToken cancellationToken = default);

    /// <summary>按指定预算生成题目，可通过观察器跟踪模型调用和每次尝试的结果。</summary>
    Task<QuestionGenerationResult> RunAsync(
        QuestionContextSnapshot context,
        QuestionBlueprint blueprint,
        QuestionGenerationBudget budget,
        IGenerationAttemptObserver? observer,
        CancellationToken cancellationToken = default);

    /// <summary>将已通过的题目加入当前实例的批内去重记录。未通过、缺少候选题目或指纹已存在时返回 <c>false</c>。</summary>
    bool CommitAccepted(QuestionGenerationResult result);
}
