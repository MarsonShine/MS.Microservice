using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using MS.Microservice.AI.QuestionGeneration.Contracts;

namespace MS.Microservice.AI.QuestionGeneration.Pipeline;

/// <summary>在一次出题预算内生成、校验、审查和修复候选题目。</summary>
/// <remarks>批内去重记录属于当前实例。同一批题目应复用此实例，并在采纳结果时调用 <see cref="CommitAccepted"/>。</remarks>
public sealed class QuestionGenerationHarness(
    IQuestionModelClient modelClient,
    QuestionDefinitionRegistry definitions,
    IQuestionPromptProvider prompts,
    IQuestionDuplicateDetector duplicateDetector) : IQuestionGenerationHarness
{
    private static readonly Workflow Graph = BuildWorkflow();
    private static readonly JsonSerializerOptions ComparisonOptions = JsonSerializerOptions.Web;
    private readonly object batchGate = new();
    private readonly List<QuestionReference> acceptedInBatch = [];

    /// <inheritdoc/>
    public Task<QuestionGenerationResult> GenerateAsync(
        QuestionContextSnapshot context,
        QuestionBlueprint blueprint,
        QuestionGenerationBudget? budget = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(
            context,
            blueprint,
            budget ?? QuestionGenerationBudget.Balanced,
            observer: null,
            cancellationToken);

    /// <inheritdoc/>
    public async Task<QuestionGenerationResult> RunAsync(
        QuestionContextSnapshot context,
        QuestionBlueprint blueprint,
        QuestionGenerationBudget budget,
        IGenerationAttemptObserver? observer,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(blueprint);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();

        var definition = definitions.GetRequired(blueprint.QuestionType);
        var state = new RunState(this, context, definition, blueprint, budget, observer, cancellationToken);
        var preflight = ValidatePreflight(context, blueprint);
        if (preflight.Count > 0)
        {
            return state.Result(QuestionGenerationStopReason.Ineligible, issues: preflight);
        }

        var eligibility = definition.CheckEligibility(context, blueprint);
        if (!eligibility.IsEligible)
        {
            return state.Result(QuestionGenerationStopReason.Ineligible, issues: eligibility.Issues);
        }

        await using var run = await InProcessExecution.Concurrent.RunAsync(Graph, state).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (run.OutgoingEvents.OfType<WorkflowErrorEvent>().FirstOrDefault() is { Exception: { } error })
        {
            var cause = error is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : error;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
        }

        return run.OutgoingEvents.OfType<WorkflowOutputEvent>().Single().Data as QuestionGenerationResult
            ?? throw new InvalidOperationException("出题工作流缺少结果。");
    }

    private static Workflow BuildWorkflow()
    {
        Func<RunState, ValueTask<RunState>> draft = state => state.Host.DraftAsync(state);
        Func<RunState, ValueTask<RunState>> review = state => state.Host.ReviewAsync(state);
        Func<RunState, ValueTask<RunState>> repair = state => state.Host.RepairAsync(state);
        Func<RunState, RunState> validate = Validate;
        Func<RunState, QuestionGenerationResult> finish = state => state.Outcome!;
        var draftStep = draft.BindAsExecutor("draft", threadsafe: true);
        var checkStep = validate.BindAsExecutor("validate", threadsafe: true);
        var reviewStep = review.BindAsExecutor("review", threadsafe: true);
        var repairStep = repair.BindAsExecutor("repair", threadsafe: true);
        var finishStep = finish.BindAsExecutor("finish", threadsafe: true);

        void CheckOrStop(SwitchBuilder branches) => branches
            .AddCase<RunState>(state => state!.Outcome is not null, [finishStep])
            .WithDefault([checkStep]);

        return new WorkflowBuilder(draftStep)
            .AddSwitch(draftStep, CheckOrStop)
            .AddSwitch(checkStep, branches => branches
                .AddCase<RunState>(state => state!.Validation.IsValid, [reviewStep])
                .WithDefault([repairStep]))
            .AddSwitch(reviewStep, branches => branches
                .AddCase<RunState>(state => state!.Outcome is not null, [finishStep])
                .WithDefault([repairStep]))
            .AddSwitch(repairStep, CheckOrStop)
            .WithOutputFrom(finishStep)
            .Build();
    }

    private async ValueTask<RunState> DraftAsync(RunState state)
    {
        var request = new QuestionDraftRequest
        {
            Blueprint = state.Blueprint,
            Context = state.Context,
            Prompt = prompts.Get(state.Blueprint.QuestionType, QuestionPromptStage.Draft),
            ResponseType = state.Definition.CandidateType,
        };
        var draft = await CallWithFormatRetryAsync(state, QuestionGenerationAttemptStage.Draft, 0, null,
            token => modelClient.DraftAsync(request, token), state.Token).ConfigureAwait(false);
        if (state.IsBudgetExceeded || !draft.IsSuccess)
        {
            state.Outcome = state.Result(state.IsBudgetExceeded
                ? QuestionGenerationStopReason.BudgetExceeded
                : MapFailure(draft.Failure, QuestionGenerationStopReason.DraftFailed));
        }
        else
        {
            state.Candidate = draft.Value!;
        }

        return state;
    }

    private static RunState Validate(RunState state)
    {
        state.Token.ThrowIfCancellationRequested();
        // 修复后的候选必须重新校验，上一版的审查意见不能用于验收新版本。
        state.Evaluation = null;
        state.Validation = ValidateCandidate(state.Candidate, state.Definition, state.Blueprint, state.Context);
        state.Issues = state.Validation.Issues.Where(issue => issue.IsBlocking).ToArray();
        return state;
    }

    private async ValueTask<RunState> ReviewAsync(RunState state)
    {
        var request = new QuestionReviewRequest
        {
            Blueprint = state.Blueprint,
            Context = state.Context,
            Prompt = prompts.Get(state.Blueprint.QuestionType, QuestionPromptStage.Review),
            ResponseType = typeof(QuestionEvaluation),
            Candidate = state.Candidate,
            Validation = state.Validation,
            Rubric = state.Definition.Rubric,
        };
        var review = await CallWithFormatRetryAsync(state, QuestionGenerationAttemptStage.Review,
            state.RepairAttempt, state.Candidate, token => modelClient.ReviewAsync(request, token),
            state.Token).ConfigureAwait(false);
        if (state.IsBudgetExceeded || !review.IsSuccess)
        {
            return state.Stop(state.IsBudgetExceeded
                ? QuestionGenerationStopReason.BudgetExceeded
                : MapFailure(review.Failure, QuestionGenerationStopReason.ReviewFailed));
        }

        var evaluation = state.Evaluation = review.Value!;
        var issues = (evaluation.Issues ?? []).Concat(ValidateEvaluation(evaluation, request.Rubric)).ToArray();
        if (evaluation.Decision == QuestionEvaluationDecision.Reject)
        {
            return state.Stop(QuestionGenerationStopReason.ReviewRejected, issues);
        }

        state.Issues = issues.Where(issue => issue.IsBlocking).ToArray();
        if (evaluation.Decision != QuestionEvaluationDecision.Accept || state.Issues.Count != 0)
        {
            return state;
        }

        QuestionDuplicateMatch? duplicate;
        lock (batchGate)
        {
            duplicate = duplicateDetector.FindDuplicate(
                state.Candidate, state.Definition, state.Context, acceptedInBatch.ToArray());
        }

        return duplicate is null
            ? state.Stop(QuestionGenerationStopReason.Accepted)
            : state.Stop(QuestionGenerationStopReason.DuplicateDetected,
                [new("duplicate_question", QuestionIssueSeverity.Error, "candidate", duplicate.Reason, Repairable: false)]);
    }

    private async ValueTask<RunState> RepairAsync(RunState state)
    {
        state.Token.ThrowIfCancellationRequested();
        if (state.RepairAttempt >= state.Budget.MaxRepairAttempts)
        {
            return state.Stop(QuestionGenerationStopReason.RepairExhausted, state.Issues);
        }

        var fields = AllowedFields(state);
        if (fields.Length == 0)
        {
            return state.Stop(QuestionGenerationStopReason.ValidationFailed, state.Issues);
        }

        var signature = CreateProgressSignature(state.Candidate, state.Issues);
        if (signature == state.PreviousSignature)
        {
            return state.Stop(QuestionGenerationStopReason.NoProgress, state.Issues);
        }

        state.PreviousSignature = signature;
        state.RepairAttempt++;
        var request = new QuestionRepairRequest
        {
            Blueprint = state.Blueprint,
            Context = state.Context,
            Prompt = prompts.Get(state.Blueprint.QuestionType, QuestionPromptStage.Repair),
            ResponseType = state.Definition.CandidateType,
            Candidate = state.Candidate,
            // 修复只需要通过字段检查的阻断问题。审查摘要和其他建议留在审查记录中。
            Issues = state.Issues,
            RepairAttempt = state.RepairAttempt,
            AllowedFields = Array.AsReadOnly(fields),
        };
        var repaired = await CallWithFormatRetryAsync(state, QuestionGenerationAttemptStage.Repair,
            state.RepairAttempt, state.Candidate, token => modelClient.RepairAsync(request, token),
            state.Token).ConfigureAwait(false);
        if (state.IsBudgetExceeded || !repaired.IsSuccess)
        {
            return state.Stop(state.IsBudgetExceeded
                ? QuestionGenerationStopReason.BudgetExceeded
                : MapFailure(repaired.Failure, QuestionGenerationStopReason.RepairFailed));
        }

        var violation = FindRepairScopeViolation(state.Candidate, repaired.Value!, state.Definition, fields);
        if (violation is not null)
        {
            state.Outcome = state.Result(QuestionGenerationStopReason.ValidationFailed, repaired.Value, issues: [violation]);
        }
        else
        {
            state.Candidate = repaired.Value!;
        }

        return state;
    }

    // 审查模型只能提出修改建议。只要有一个阻断问题无法在题型允许的范围内修复，就不发送修复请求。
    private static string[] AllowedFields(RunState state)
    {
        if (state.Issues.Count == 0 || state.Issues.Any(issue => !issue.Repairable || string.IsNullOrWhiteSpace(issue.Field)))
        {
            return [];
        }

        var fields = state.Issues.Select(issue => TopLevelField(issue.Field)).Distinct(StringComparer.Ordinal).ToArray();
        var contract = ComparisonOptions.GetTypeInfo(state.Definition.CandidateType);
        return fields.All(field => !IsImmutable(state.Definition, field) &&
            contract.Properties.Any(property => property.Name == field && property.Get is not null))
            ? fields
            : [];
    }

    private static bool IsImmutable(IQuestionDefinition definition, string field) =>
        field is "blueprintId" or "questionType" || definition.ImmutableFields.Contains(field);

    /// <inheritdoc/>
    public bool CommitAccepted(QuestionGenerationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Accepted || result.Candidate is null)
        {
            return false;
        }

        var definition = definitions.GetRequired(result.Candidate.QuestionType);
        var reference = ExactQuestionDuplicateDetector.CreateReference(result.Candidate, definition);
        lock (batchGate)
        {
            if (acceptedInBatch.Any(item =>
                    string.Equals(item.Fingerprint, reference.Fingerprint, StringComparison.Ordinal)))
            {
                return false;
            }

            acceptedInBatch.Add(reference);
            return true;
        }
    }

    private static IReadOnlyList<QuestionValidationIssue> ValidatePreflight(
        QuestionContextSnapshot context,
        QuestionBlueprint blueprint)
    {
        var issues = new List<QuestionValidationIssue>();
        if (!string.Equals(context.Hash, blueprint.ContextHash, StringComparison.Ordinal))
        {
            issues.Add(new(
                "context_hash_mismatch",
                QuestionIssueSeverity.Critical,
                "contextHash",
                "The blueprint and context hashes do not match.",
                Repairable: false));
        }

        if (!string.Equals(context.Version, blueprint.ContextVersion, StringComparison.Ordinal))
        {
            issues.Add(new(
                "context_version_mismatch",
                QuestionIssueSeverity.Critical,
                "contextVersion",
                "The blueprint and context versions do not match.",
                Repairable: false));
        }

        return issues;
    }

    private static QuestionValidationResult ValidateCandidate(
        QuestionCandidate candidate,
        IQuestionDefinition definition,
        QuestionBlueprint blueprint,
        QuestionContextSnapshot context)
    {
        var issues = new List<QuestionValidationIssue>();
        if (candidate.GetType() != definition.CandidateType)
        {
            issues.Add(new(
                "candidate_contract_mismatch",
                QuestionIssueSeverity.Critical,
                "candidate",
                $"Expected '{definition.CandidateType.Name}' but received '{candidate.GetType().Name}'.",
                Repairable: false));
            return new(issues);
        }

        if (!string.Equals(candidate.BlueprintId, blueprint.BlueprintId, StringComparison.Ordinal))
        {
            issues.Add(new(
                "blueprint_id_mismatch",
                QuestionIssueSeverity.Critical,
                "blueprintId",
                "The candidate changed the blueprint identity.",
                Repairable: false));
        }

        if (candidate.QuestionType != blueprint.QuestionType)
        {
            issues.Add(new(
                "question_type_mismatch",
                QuestionIssueSeverity.Critical,
                "questionType",
                "The candidate changed the question type.",
                Repairable: false));
        }

        issues.AddRange(definition.Validate(candidate, blueprint, context).Issues);
        return new(issues);
    }

    private static IReadOnlyList<QuestionValidationIssue> ValidateEvaluation(
        QuestionEvaluation evaluation,
        QuestionReviewRubric rubric)
    {
        var issues = new List<QuestionValidationIssue>();
        if (evaluation.Scores is null)
        {
            return
            [
                new(
                    "review_scores_missing",
                    QuestionIssueSeverity.Error,
                    "scores",
                    "Reviewer did not return a score collection.",
                    Repairable: true),
            ];
        }

        var duplicateDimensions = evaluation.Scores
            .Where(score => !string.IsNullOrWhiteSpace(score.Dimension))
            .GroupBy(score => score.Dimension, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicateDimensions.Length > 0)
        {
            issues.Add(new(
                "review_dimension_duplicate",
                QuestionIssueSeverity.Error,
                "scores",
                $"Reviewer returned duplicate score dimensions: {string.Join(", ", duplicateDimensions)}.",
                Repairable: true));
        }

        var scores = evaluation.Scores
            .Where(score => !string.IsNullOrWhiteSpace(score.Dimension))
            .GroupBy(score => score.Dimension, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Score,
                StringComparer.OrdinalIgnoreCase);
        foreach (var dimension in rubric.RequiredDimensions)
        {
            if (!scores.TryGetValue(dimension, out var score))
            {
                issues.Add(new(
                    "review_dimension_missing",
                    QuestionIssueSeverity.Error,
                    "scores",
                    $"Reviewer did not score required dimension '{dimension}'.",
                    Repairable: true));
                continue;
            }

            if (score is < 0 or > 100)
            {
                issues.Add(new(
                    "review_score_out_of_range",
                    QuestionIssueSeverity.Error,
                    "scores",
                    $"Reviewer score '{dimension}' must be between 0 and 100.",
                    Repairable: true));
            }
            else if (score < rubric.MinimumDimensionScore)
            {
                issues.Add(new(
                    "review_dimension_below_threshold",
                    QuestionIssueSeverity.Error,
                    "candidate",
                    $"Reviewer score '{dimension}' is below the required threshold.",
                    Repairable: true));
            }
        }

        if (evaluation.AverageScore < rubric.MinimumAverageScore)
        {
            issues.Add(new(
                "review_average_below_threshold",
                QuestionIssueSeverity.Error,
                "candidate",
                "Reviewer average score is below the required threshold.",
                Repairable: true));
        }

        return issues;
    }

    private async Task<QuestionModelResult<T>> CallWithFormatRetryAsync<T>(
        RunState state,
        QuestionGenerationAttemptStage stage,
        int repairAttempt,
        QuestionCandidate? inputCandidate,
        Func<CancellationToken, Task<QuestionModelResult<T>>> invoke,
        CancellationToken cancellationToken)
        where T : class
    {
        QuestionModelResult<T>? result = null;
        // 这里重试的是无法解析的模型输出。供应商不支持某种格式时的降级由模型客户端处理，计为同一次调用。
        for (var formatAttempt = 0; formatAttempt <= state.Budget.MaxFormatRetriesPerStage; formatAttempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.CanCallModel)
            {
                state.IsBudgetExceeded = true;
                return result ?? QuestionModelResult<T>.Failed(new(
                    QuestionModelFailureKind.Permanent,
                    "budget_exceeded",
                    "The model call budget was exhausted.",
                    Retryable: false));
            }

            var sequence = state.NextSequence();
            var invocation = new QuestionGenerationInvocation(
                sequence,
                stage,
                repairAttempt,
                $"{state.Blueprint.BlueprintId}:{stage}:{sequence}");
            if (state.Observer is not null)
            {
                await state.Observer.OnInvocationStartingAsync(invocation, cancellationToken)
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            result = await invoke(cancellationToken).ConfigureAwait(false);
            var attempt = new QuestionGenerationAttempt(
                sequence,
                stage,
                repairAttempt,
                result.Metadata,
                result.Failure,
                inputCandidate,
                result.Value as QuestionCandidate,
                Evaluation: result.Value as QuestionEvaluation);
            await state.RecordAsync(attempt, cancellationToken).ConfigureAwait(false);
            if (state.IsBudgetExceeded ||
                result.Failure?.Kind != QuestionModelFailureKind.InvalidStructuredOutput)
            {
                return result;
            }
        }

        return result!;
    }

    private static QuestionValidationIssue? FindRepairScopeViolation(
        QuestionCandidate before,
        QuestionCandidate after,
        IQuestionDefinition definition,
        IReadOnlyList<string> allowedFields)
    {
        if (before.GetType() != after.GetType())
        {
            return new(
                "repair_contract_changed",
                QuestionIssueSeverity.Critical,
                "candidate",
                "Repair changed the candidate contract type.",
                Repairable: false);
        }

        var beforeJson = JsonSerializer.SerializeToElement(before, before.GetType(), ComparisonOptions);
        var afterJson = JsonSerializer.SerializeToElement(after, after.GetType(), ComparisonOptions);
        var beforeProperties = beforeJson.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        var afterProperties = afterJson.EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
        // 模型可能改动未授权字段。按顶层 JSON 字段比较增删和修改，即使允许列表包含不可变字段也要拒绝改动。
        var allowed = new HashSet<string>(allowedFields, StringComparer.Ordinal);
        var changedOutsideScope = beforeProperties.Keys
            .Union(afterProperties.Keys, StringComparer.Ordinal)
            .Where(field =>
            {
                var changed = !beforeProperties.TryGetValue(field, out var beforeValue) ||
                    !afterProperties.TryGetValue(field, out var afterValue) ||
                    !JsonElement.DeepEquals(beforeValue, afterValue);
                return changed && (IsImmutable(definition, field) || !allowed.Contains(field));
            })
            .Order(StringComparer.Ordinal)
            .ToArray();
        return changedOutsideScope.Length == 0
            ? null
            : new(
                "repair_scope_violation",
                QuestionIssueSeverity.Critical,
                "candidate",
                $"Repair modified fields outside its allowlist: {string.Join(", ", changedOutsideScope)}.",
                Repairable: false);
    }

    private static string TopLevelField(string field)
    {
        var separator = field.IndexOfAny(['.', '[']);
        return separator < 0 ? field : field[..separator];
    }

    private static string CreateProgressSignature(
        QuestionCandidate candidate,
        IEnumerable<QuestionValidationIssue> issues)
    {
        var candidateJson = JsonSerializer.Serialize(candidate, candidate.GetType(), ComparisonOptions);
        var issueCodes = string.Join(
            '|',
            issues.Select(issue => $"{issue.Code}:{issue.Field}").Order(StringComparer.Ordinal));
        return $"{candidateJson}|{issueCodes}";
    }

    private static QuestionGenerationStopReason MapFailure(
        QuestionModelFailure? failure,
        QuestionGenerationStopReason fallback) =>
        failure?.Kind switch
        {
            QuestionModelFailureKind.Refusal => QuestionGenerationStopReason.ModelRefusal,
            QuestionModelFailureKind.Truncated => QuestionGenerationStopReason.InvalidStructuredOutput,
            QuestionModelFailureKind.InvalidStructuredOutput => QuestionGenerationStopReason.InvalidStructuredOutput,
            _ => fallback,
        };

    private sealed class RunState(
        QuestionGenerationHarness host,
        QuestionContextSnapshot context,
        IQuestionDefinition definition,
        QuestionBlueprint blueprint,
        QuestionGenerationBudget budget,
        IGenerationAttemptObserver? observer,
        CancellationToken token)
    {
        private readonly List<QuestionGenerationAttempt> attempts = [];
        private int sequence;

        public QuestionGenerationHarness Host { get; } = host;
        public QuestionContextSnapshot Context { get; } = context;
        public IQuestionDefinition Definition { get; } = definition;
        public CancellationToken Token { get; } = token;
        public QuestionCandidate Candidate
        {
            get => field ?? throw new InvalidOperationException("校验前必须先生成候选题目。");
            set;
        }
        public QuestionValidationResult Validation
        {
            get; set;
        } = QuestionValidationResult.Success;
        public QuestionEvaluation? Evaluation
        {
            get; set;
        }
        public IReadOnlyList<QuestionValidationIssue> Issues
        {
            get; set;
        } = [];
        public int RepairAttempt
        {
            get; set;
        }
        public string? PreviousSignature
        {
            get; set;
        }
        public QuestionGenerationResult? Outcome
        {
            get; set;
        }

        public RunState Stop(QuestionGenerationStopReason reason, IReadOnlyList<QuestionValidationIssue>? issues = null)
        {
            Outcome = Result(reason, Candidate, Validation, Evaluation, issues);
            return this;
        }

        public QuestionBlueprint Blueprint { get; } = blueprint;

        public QuestionGenerationBudget Budget { get; } = budget;

        public IGenerationAttemptObserver? Observer { get; } = observer;

        public bool IsBudgetExceeded
        {
            get; set;
        }

        public int ModelCalls => attempts.Count;

        public int TotalTokens => attempts.Sum(attempt => attempt.Metadata.TotalTokens);

        public decimal TotalEstimatedCost => attempts.Sum(attempt => attempt.Metadata.EstimatedCost);

        public bool CanCallModel =>
            ModelCalls < Budget.MaxModelCalls &&
            TotalTokens < Budget.MaxTotalTokens &&
            (Budget.MaxEstimatedCost is null || TotalEstimatedCost < Budget.MaxEstimatedCost.Value);

        public int NextSequence() => ++sequence;

        public async ValueTask RecordAsync(
            QuestionGenerationAttempt attempt,
            CancellationToken cancellationToken)
        {
            attempts.Add(attempt);
            IsBudgetExceeded =
                ModelCalls > Budget.MaxModelCalls ||
                TotalTokens > Budget.MaxTotalTokens ||
                (Budget.MaxEstimatedCost is not null &&
                 TotalEstimatedCost > Budget.MaxEstimatedCost.Value);
            if (Observer is not null)
            {
                await Observer.OnAttemptRecordedAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
        }

        public QuestionGenerationResult Result(
            QuestionGenerationStopReason stopReason,
            QuestionCandidate? candidate = null,
            QuestionValidationResult? validation = null,
            QuestionEvaluation? evaluation = null,
            IReadOnlyList<QuestionValidationIssue>? issues = null) =>
            new()
            {
                Blueprint = Blueprint,
                StopReason = stopReason,
                Candidate = candidate,
                Validation = validation,
                Evaluation = evaluation,
                Issues = issues ?? [],
                Attempts = attempts.ToArray(),
                RepairAttempts = attempts.Count(attempt =>
                    attempt.Stage == QuestionGenerationAttemptStage.Repair),
                ModelCalls = ModelCalls,
                TotalTokens = TotalTokens,
                TotalEstimatedCost = TotalEstimatedCost,
            };
    }
}
