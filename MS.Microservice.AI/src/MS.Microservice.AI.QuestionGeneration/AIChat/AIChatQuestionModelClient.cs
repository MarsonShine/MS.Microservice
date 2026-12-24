using Microsoft.Extensions.AI;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.QuestionGeneration.Contracts;
using MS.Microservice.AI.QuestionGeneration.Prompts;
using MS.Microservice.AI.QuestionGeneration.Serialization;

namespace MS.Microservice.AI.QuestionGeneration.AIChat;

/// <summary>按出题、审查和修复场景调用聊天模型，并按宿主指定的 JSON 契约解析结果。</summary>
/// <remarks>仅当供应商明确表示不支持当前格式时，才从 JSON Schema 依次降级到 JSON 对象和纯文本。切换格式会发起新的模型请求，
/// 即使使用纯文本，返回内容也必须满足原来的 JSON 契约。</remarks>
public sealed class AIChatQuestionModelClient(
    IChatClient chatClient,
    IAIModelResolver modelResolver,
    IQuestionJsonContract jsonContract,
    IOptions<QuestionGenerationOptions> options,
    TimeProvider timeProvider,
    ILogger<AIChatQuestionModelClient> logger) : IQuestionModelClient
{
    private readonly ConcurrentDictionary<string, StructuredFormatCapability> capabilities =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>根据出题蓝图和上下文生成候选题目，交由后续步骤校验。</summary>
    public Task<QuestionModelResult<QuestionCandidate>> DraftAsync(
        QuestionDraftRequest request,
        CancellationToken cancellationToken) =>
        CompleteAsync<QuestionCandidate>(
            request,
            options.Value.DraftScenario,
            new
            {
                blueprint = request.Blueprint,
                context = request.Context,
            },
            cancellationToken);

    /// <summary>将候选题目、校验结果和评分规则发送给审查模型，返回审查意见。</summary>
    public Task<QuestionModelResult<QuestionEvaluation>> ReviewAsync(
        QuestionReviewRequest request,
        CancellationToken cancellationToken) =>
        CompleteAsync<QuestionEvaluation>(
            request,
            options.Value.ReviewScenario,
            new
            {
                blueprint = request.Blueprint,
                context = request.Context,
                // Use the host candidate contract for this nested JSON value.
                candidate = (object)request.Candidate,
                validation = request.Validation,
                rubric = request.Rubric,
            },
            cancellationToken);

    /// <summary>将问题清单和允许修改的字段发送给修复模型，返回仍需校验的候选题目。</summary>
    public Task<QuestionModelResult<QuestionCandidate>> RepairAsync(
        QuestionRepairRequest request,
        CancellationToken cancellationToken) =>
        CompleteAsync<QuestionCandidate>(
            request,
            options.Value.RepairScenario,
            new
            {
                blueprint = request.Blueprint,
                context = request.Context,
                candidate = (object)request.Candidate,
                issues = request.Issues,
                review = request.Evaluation,
                repairAttempt = request.RepairAttempt,
                allowedFields = request.AllowedFields,
            },
            cancellationToken);

    private async Task<QuestionModelResult<T>> CompleteAsync<T>(
        QuestionModelRequest request,
        string scenario,
        object envelope,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(scenario);

        ChatMessage[] messages =
        [
            new(ChatRole.System, DefaultQuestionPromptProvider.WithInputBoundary(request.Prompt.SystemInstructions)),
            new(ChatRole.User, jsonContract.Serialize(envelope))
        ];
        var options = new AIChatOptions
        {
            Scenario = scenario,
            RequestId = $"{request.Blueprint.BlueprintId}:{request.Prompt.Id}"
        };
        // 此处解析模型只为确定缓存键。不同场景可能共用同一模型，同名模型在不同供应商上的格式支持也可能不同。
        var resolved = modelResolver.ResolveChatModel(options);
        var capabilityKey = $"{resolved.Provider}:{resolved.Model}";
        var capability = capabilities.GetOrAdd(
            capabilityKey,
            StructuredFormatCapability.JsonSchema);
        var startedAt = timeProvider.GetTimestamp();

        try
        {
            while (true)
            {
                var attempt = options.Clone();
                attempt.ResponseFormat = capability switch
                {
                    StructuredFormatCapability.JsonSchema => ChatResponseFormat.ForJsonSchema(
                        jsonContract.GetStrictSchema(request.ResponseType), request.Prompt.SchemaName),
                    StructuredFormatCapability.JsonObject => ChatResponseFormat.Json,
                    StructuredFormatCapability.Text => ChatResponseFormat.Text,
                    _ => throw new InvalidOperationException("Unknown structured output capability."),
                };
                try
                {
                    var response = await chatClient.GetResponseAsync(messages, attempt, cancellationToken).ConfigureAwait(false);
                    capabilities[capabilityKey] = capability;
                    return ParseResponse<T>(request.ResponseType, response, startedAt);
                }
                catch (AIProviderException exception)
                    when (exception.ErrorCode == AIErrorCodes.UnsupportedResponseFormat &&
                          capability != StructuredFormatCapability.Text)
                {
                    capability = capability == StructuredFormatCapability.JsonSchema
                        ? StructuredFormatCapability.JsonObject
                        : StructuredFormatCapability.Text;
                    capabilities[capabilityKey] = capability;
                    logger.LogInformation(
                        "AI provider {Provider} model {Model} does not support the requested response format; downgrading to {Format}.",
                        resolved.Provider,
                        resolved.Model,
                        capability);
                }
            }
        }
        catch (AIContentSafetyException exception)
        {
            return Failed<T>(
                QuestionModelFailureKind.Refusal,
                exception.ErrorCode,
                exception.Message,
                retryable: false,
                exception,
                startedAt);
        }
        catch (AIException exception)
        {
            return Failed<T>(
                exception.IsTransient
                    ? QuestionModelFailureKind.Transient
                    : QuestionModelFailureKind.Permanent,
                exception.ErrorCode,
                exception.Message,
                exception.IsTransient,
                exception,
                startedAt);
        }
    }

    private QuestionModelResult<T> ParseResponse<T>(
        Type responseType,
        ChatResponse response,
        long startedAt)
        where T : class
    {
        var metadata = Metadata(response, startedAt);
        if (string.Equals(response.FinishReason?.Value, "length", StringComparison.OrdinalIgnoreCase))
        {
            return QuestionModelResult<T>.Failed(
                new(
                    QuestionModelFailureKind.Truncated,
                    "model_output_truncated",
                    "The model response was truncated.",
                    Retryable: true),
                metadata);
        }

        if (response.FinishReason?.Value.Contains("content_filter", StringComparison.OrdinalIgnoreCase) == true ||
            response.FinishReason?.Value.Contains("safety", StringComparison.OrdinalIgnoreCase) == true)
        {
            return QuestionModelResult<T>.Failed(
                new(
                    QuestionModelFailureKind.Refusal,
                    "model_output_filtered",
                    "The model response was filtered by the provider.",
                    Retryable: false),
                metadata);
        }

        if (string.IsNullOrWhiteSpace(response.Text))
        {
            return QuestionModelResult<T>.Failed(
                new(
                    QuestionModelFailureKind.InvalidStructuredOutput,
                    "empty_structured_output",
                    "The model returned an empty response.",
                    Retryable: true),
                metadata);
        }

        try
        {
            var value = jsonContract.Deserialize(response.Text, responseType);
            return value is T typed
                ? QuestionModelResult<T>.Success(typed, metadata)
                : QuestionModelResult<T>.Failed(
                    new(
                        QuestionModelFailureKind.InvalidStructuredOutput,
                        "structured_output_type_mismatch",
                        $"Expected '{responseType.Name}' but received '{value.GetType().Name}'.",
                        Retryable: true),
                    metadata);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(
                exception,
                "AI provider {Provider} model {Model} returned invalid structured question output.",
                response.AdditionalProperties?.GetValueOrDefault(AIChatMetadata.Provider) as string,
                response.ModelId);
            return QuestionModelResult<T>.Failed(
                new(
                    QuestionModelFailureKind.InvalidStructuredOutput,
                    "invalid_structured_output",
                    exception.Message,
                    Retryable: true),
                metadata);
        }
    }

    private QuestionModelResult<T> Failed<T>(
        QuestionModelFailureKind kind,
        string code,
        string message,
        bool retryable,
        AIException exception,
        long startedAt)
        where T : class =>
        QuestionModelResult<T>.Failed(
            new(kind, code, message, retryable),
            new(
                exception.ProviderRequestId,
                exception.Provider,
                exception.Model,
                null,
                0,
                0,
                timeProvider.GetElapsedTime(startedAt)));

    private QuestionModelCallMetadata Metadata(ChatResponse response, long startedAt) =>
        new(
            response.AdditionalProperties?.GetValueOrDefault(AIChatMetadata.ProviderRequestId) as string,
            response.AdditionalProperties?.GetValueOrDefault(AIChatMetadata.Provider) as string,
            response.ModelId,
            response.FinishReason?.Value,
            checked((int)(response.Usage?.InputTokenCount ?? 0)),
            checked((int)(response.Usage?.OutputTokenCount ?? 0)),
            timeProvider.GetElapsedTime(startedAt));

    private enum StructuredFormatCapability
    {
        Text = 0,
        JsonObject = 1,
        JsonSchema = 2,
    }
}
