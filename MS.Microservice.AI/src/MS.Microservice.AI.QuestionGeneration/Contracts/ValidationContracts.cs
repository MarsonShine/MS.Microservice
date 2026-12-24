namespace MS.Microservice.AI.QuestionGeneration.Contracts;

public enum QuestionIssueSeverity
{
    Information = 0,
    Warning = 1,
    Error = 2,
    Critical = 3,
}

/// <summary>描述一个校验问题。严重程度决定是否阻断，<c>Repairable</c> 决定能否交给模型修复。</summary>
public sealed record QuestionValidationIssue(
    string Code,
    QuestionIssueSeverity Severity,
    string Field,
    string Message,
    bool Repairable)
{
    public bool IsBlocking => Severity is QuestionIssueSeverity.Error or QuestionIssueSeverity.Critical;
}

public sealed record QuestionValidationResult(IReadOnlyList<QuestionValidationIssue> Issues)
{
    public static QuestionValidationResult Success { get; } = new([]);

    public bool IsValid => Issues.All(issue => !issue.IsBlocking);
}

public sealed record QuestionEligibilityResult(IReadOnlyList<QuestionValidationIssue> Issues)
{
    public static QuestionEligibilityResult Eligible { get; } = new([]);

    public bool IsEligible => Issues.All(issue => !issue.IsBlocking);
}

public enum QuestionEvaluationDecision
{
    Accept = 1,
    Repair = 2,
    Reject = 3,
}

public sealed record QuestionEvaluationScore(string Dimension, int Score);

public sealed record QuestionReviewRubric(
    IReadOnlyList<string> RequiredDimensions,
    int MinimumAverageScore = 80,
    int MinimumDimensionScore = 70);

/// <summary>记录模型的审查意见。即使模型建议接受，仍须校验评分维度、分数和阻断性问题。</summary>
public sealed record QuestionEvaluation(
    QuestionEvaluationDecision Decision,
    IReadOnlyList<QuestionEvaluationScore> Scores,
    IReadOnlyList<QuestionValidationIssue> Issues,
    string Summary)
{
    public int AverageScore => Scores.Count == 0 ? 0 : (int)Scores.Average(score => score.Score);
}
