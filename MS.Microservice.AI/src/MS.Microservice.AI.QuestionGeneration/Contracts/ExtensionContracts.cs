namespace MS.Microservice.AI.QuestionGeneration.Contracts;

/// <summary>定义一种题型的候选结构、适用条件、校验规则、评分标准和去重方式。</summary>
public interface IQuestionDefinition
{
    QuestionTypeId QuestionType
    {
        get;
    }

    Type CandidateType
    {
        get;
    }

    QuestionReviewRubric Rubric
    {
        get;
    }

    /// <summary>列出修复时禁止改动的顶层 JSON 字段名。蓝图标识和题型始终受保护。</summary>
    IReadOnlySet<string> ImmutableFields
    {
        get;
    }

    QuestionEligibilityResult CheckEligibility(
        QuestionContextSnapshot context,
        QuestionBlueprint blueprint);

    QuestionValidationResult Validate(
        QuestionCandidate candidate,
        QuestionBlueprint blueprint,
        QuestionContextSnapshot context);

    /// <summary>提取用于判断重复的题目内容。相同题目应产生稳定的比较文本。</summary>
    string BuildComparableText(QuestionCandidate candidate);
}

/// <summary>按题型标识索引宿主提供的定义。重复注册同一题型会在构造时引发 <see cref="InvalidOperationException"/>。</summary>
public sealed class QuestionDefinitionRegistry
{
    private readonly IReadOnlyDictionary<QuestionTypeId, IQuestionDefinition> definitions;

    public QuestionDefinitionRegistry(IEnumerable<IQuestionDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var materialized = definitions.ToArray();
        var duplicate = materialized
            .GroupBy(definition => definition.QuestionType)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"Question type '{duplicate.Key}' has more than one registered definition.");
        }

        this.definitions = materialized.ToDictionary(definition => definition.QuestionType);
    }

    public IQuestionDefinition GetRequired(QuestionTypeId questionType) =>
        definitions.TryGetValue(questionType, out var definition)
            ? definition
            : throw new KeyNotFoundException($"No question definition is registered for '{questionType}'.");
}

public sealed record QuestionTarget(QuestionTypeId QuestionType, int Count);

public sealed record QuestionPlanningRequest(
    string TaskKey,
    IReadOnlyList<QuestionTarget> Targets,
    QuestionPipelineManifest Manifest);

public sealed record QuestionBlueprintPlan(
    IReadOnlyList<QuestionBlueprint> Blueprints,
    IReadOnlyList<QuestionValidationIssue> Issues)
{
    public bool IsValid => Issues.All(issue => !issue.IsBlocking);
}

public interface IQuestionBlueprintPlanner
{
    ValueTask<QuestionBlueprintPlan> PlanAsync(
        QuestionPlanningRequest request,
        QuestionContextSnapshot context,
        CancellationToken cancellationToken = default);
}

public enum QuestionPromptStage
{
    Draft = 1,
    Review = 2,
    Repair = 3,
}

public sealed record QuestionPromptSpecification(
    string Id,
    string Version,
    string SystemInstructions,
    string SchemaName);

public interface IQuestionPromptProvider
{
    QuestionPromptSpecification Get(QuestionTypeId questionType, QuestionPromptStage stage);
}

public sealed record QuestionDuplicateMatch(string Fingerprint, string Reason);

public interface IQuestionDuplicateDetector
{
    QuestionDuplicateMatch? FindDuplicate(
        QuestionCandidate candidate,
        IQuestionDefinition definition,
        QuestionContextSnapshot context,
        IReadOnlyCollection<QuestionReference> acceptedInBatch);
}
