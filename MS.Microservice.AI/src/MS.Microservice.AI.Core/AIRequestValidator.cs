using Microsoft.Extensions.AI;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

internal static class AIRequestValidator
{
    public static (ChatMessage[] Messages, AIChatOptions Options) ValidateChatRequest(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, AIPayloadLimitOptions? payloadLimits = null,
        bool isStreaming = false)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var request = SnapshotOptions(options);
        ValidateCommonRequestFields(request.Provider, request.ModelId, request.Scenario);
        ValidateTimeout(request.Timeout);
        if (request.Temperature is { } temperature && (!float.IsFinite(temperature) || temperature is < 0 or >= 2))
        {
            throw new AIConfigurationException("AI chat request temperature must be within [0, 2).");
        }
        if (request.TopP is { } topP && (!float.IsFinite(topP) || topP is <= 0 or > 1))
        {
            throw new AIConfigurationException("AI chat request top_p must be within (0, 1].");
        }
        if (request.MaxOutputTokens is <= 0)
        {
            throw new AIConfigurationException("AI chat request max output tokens must be greater than 0.");
        }
        if (isStreaming && request.ResponseFormat is ChatResponseFormatJson)
        {
            throw new AIConfigurationException("Structured chat response formats are not supported for streaming requests.");
        }

        // 枚举和复制都在发送前完成，避免调用方在等待限流或读取流时改变消息内容。
        var input = messages.Select(SnapshotMessage).ToArray();
        if (input.Length == 0)
        {
            throw new AIConfigurationException("AI chat request must include at least one message.");
        }
        var maxCharacters = isStreaming ? payloadLimits?.MaxStreamingChatCharacters : payloadLimits?.MaxChatCharacters;
        ValidateCharacterLimit(input.Sum(message => message.Text.Length), maxCharacters, "AI chat request content");
        return (input, request);
    }

    private static ChatMessage SnapshotMessage(ChatMessage message, int index)
    {
        if (message is null || string.IsNullOrWhiteSpace(message.Role.Value))
        {
            throw new AIConfigurationException($"AI chat message at index {index} must specify a role.");
        }
        if (message.Role == ChatRole.Tool || message.AuthorName is not null || message.CreatedAt is not null ||
            message.MessageId is not null || message.RawRepresentation is not null || message.AdditionalProperties is { Count: > 0 } ||
            message.Contents is not [TextContent text] || text.RawRepresentation is not null ||
            text.AdditionalProperties is { Count: > 0 } || text.Annotations is { Count: > 0 })
        {
            throw new AIConfigurationException("Only a single plain text content per message is supported.");
        }
        if (string.IsNullOrWhiteSpace(text.Text))
        {
            throw new AIConfigurationException($"AI chat message at index {index} must specify content.");
        }
        return new ChatMessage(message.Role, text.Text);
    }

    private static AIChatOptions SnapshotOptions(ChatOptions? options)
    {
        if (options is null)
        {
            return new AIChatOptions();
        }
        if (options.ConversationId is not null || options.Instructions is not null || options.TopK is not null ||
            options.FrequencyPenalty is not null || options.PresencePenalty is not null || options.Seed is not null ||
            options.Reasoning is not null || options.StopSequences is { Count: > 0 } || options.Tools is { Count: > 0 } ||
            options.ToolMode is not null || options.AllowMultipleToolCalls is not null || options.AllowBackgroundResponses is not null ||
            options.ContinuationToken is not null || options.RawRepresentationFactory is not null ||
            options.AdditionalProperties is { Count: > 0 })
        {
            throw new AIConfigurationException("Unsupported chat options. Only text and structured text generation are supported.");
        }
        var snapshot = options is AIChatOptions service ? service.Clone() : new AIChatOptions
        {
            ModelId = options.ModelId,
            Temperature = options.Temperature,
            TopP = options.TopP,
            MaxOutputTokens = options.MaxOutputTokens,
            ResponseFormat = options.ResponseFormat
        };
        if (snapshot.ResponseFormat is ChatResponseFormatJson { Schema: { } schema } json)
        {
            if (string.IsNullOrWhiteSpace(json.SchemaName) || schema.ValueKind != System.Text.Json.JsonValueKind.Object ||
                json.SchemaDescription is not null)
            {
                throw new AIConfigurationException("JSON Schema requires a name and an object schema without a description.");
            }
            snapshot.ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.Clone(), json.SchemaName.Trim());
        }
        else if (snapshot.ResponseFormat is not (null or ChatResponseFormatText or ChatResponseFormatJson
        { SchemaName: null, SchemaDescription: null }) || !snapshot.Strict)
        {
            throw new AIConfigurationException("Unsupported chat response format or strict mode.");
        }
        return snapshot;
    }

    public static void ValidateTtsRequest(AITtsRequest request, AIPayloadLimitOptions? payloadLimits = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Input))
        {
            throw new AIConfigurationException("AI TTS request must include non-empty input text.");
        }

        ValidateCharacterLimit(request.Input.Length, payloadLimits?.MaxTextCharacters, "AI TTS request input");
        ValidateCommonRequestFields(request.Provider, request.Model, request.Scenario);

        if (request.Voice is not null && string.IsNullOrWhiteSpace(request.Voice))
        {
            throw new AIConfigurationException("AI TTS request voice cannot be empty.");
        }

        if (request.ResponseFormat is not null && string.IsNullOrWhiteSpace(request.ResponseFormat))
        {
            throw new AIConfigurationException("AI TTS request response format cannot be empty.");
        }

        if (request.Speed is <= 0)
        {
            throw new AIConfigurationException("AI TTS request speed must be greater than 0 when provided.");
        }

        ValidateTimeout(request.Timeout);
    }

    public static void ValidateAsrRequest(AIAsrRequest request, AIPayloadLimitOptions? payloadLimits = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateBinaryContent(request.Audio, "AI ASR request audio");
        ValidateByteLimit(request.Audio.Content.LongLength, payloadLimits?.MaxAudioBytes, "AI ASR request audio");
        ValidateCommonRequestFields(request.Provider, request.Model, request.Scenario);

        if (request.Language is not null && string.IsNullOrWhiteSpace(request.Language))
        {
            throw new AIConfigurationException("AI ASR request language cannot be empty.");
        }

        if (request.Prompt is not null && string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new AIConfigurationException("AI ASR request prompt cannot be empty.");
        }

        if (request.ResponseFormat is not null && string.IsNullOrWhiteSpace(request.ResponseFormat))
        {
            throw new AIConfigurationException("AI ASR request response format cannot be empty.");
        }

        ValidateTimeout(request.Timeout);
    }

    public static void ValidateImageGenerationRequest(AIImageGenerationRequest request, AIPayloadLimitOptions? payloadLimits = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new AIConfigurationException("AI image generation request must include a prompt.");
        }

        ValidateCharacterLimit(request.Prompt.Length, payloadLimits?.MaxImagePromptCharacters, "AI image generation request prompt");
        ValidateCommonRequestFields(request.Provider, request.Model, request.Scenario);
        ValidateImageRequestFields(request.Count, request.Size, request.Quality, request.ResponseFormat, request.Timeout);
    }

    public static void ValidateImageEditRequest(AIImageEditRequest request, AIPayloadLimitOptions? payloadLimits = null)
    {
        ValidateImageEditFields(request, payloadLimits);
        ValidateBinaryContent(request.Image, "AI image edit request image");
        ValidateByteLimit(request.Image.Content.LongLength, payloadLimits?.MaxImageBytes, "AI image edit request image");

        if (request.Mask is not null)
        {
            ValidateBinaryContent(request.Mask, "AI image edit request mask");
            ValidateByteLimit(request.Mask.Content.LongLength, payloadLimits?.MaxImageMaskBytes, "AI image edit request mask");
        }
    }

    internal static void ValidateImageEditFields(AIImageEditRequest request, AIPayloadLimitOptions? payloadLimits)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new AIConfigurationException("AI image edit request must include a prompt.");
        }

        ValidateCharacterLimit(request.Prompt.Length, payloadLimits?.MaxImagePromptCharacters, "AI image edit request prompt");
        ValidateCommonRequestFields(request.Provider, request.Model, request.Scenario);
        ValidateImageRequestFields(request.Count, request.Size, request.Quality, request.ResponseFormat, request.Timeout);
    }

    private static void ValidateCharacterLimit(int length, int? maxLength, string fieldName)
    {
        if (maxLength is not null && length > maxLength.Value)
        {
            throw new AIConfigurationException($"{fieldName} exceeds the configured limit of {maxLength.Value} characters.");
        }
    }

    private static void ValidateByteLimit(long length, long? maxLength, string fieldName)
    {
        if (maxLength is not null && length > maxLength.Value)
        {
            throw new AIConfigurationException($"{fieldName} exceeds the configured limit of {maxLength.Value} bytes.");
        }
    }

    private static void ValidateImageRequestFields(int? count, string? size, string? quality, string? responseFormat, TimeSpan? timeout)
    {
        if (count is <= 0)
        {
            throw new AIConfigurationException("AI image request count must be greater than 0.");
        }

        if (size is not null && string.IsNullOrWhiteSpace(size))
        {
            throw new AIConfigurationException("AI image request size cannot be empty.");
        }

        if (quality is not null && string.IsNullOrWhiteSpace(quality))
        {
            throw new AIConfigurationException("AI image request quality cannot be empty.");
        }

        if (responseFormat is not null && string.IsNullOrWhiteSpace(responseFormat))
        {
            throw new AIConfigurationException("AI image request response format cannot be empty.");
        }

        ValidateTimeout(timeout);
    }

    private static void ValidateBinaryContent(AIBinaryContent content, string fieldName)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (content.Content.Length == 0)
        {
            throw new AIConfigurationException($"{fieldName} must include binary content.");
        }
    }

    private static void ValidateCommonRequestFields(string? provider, string? model, string? scenario)
    {
        if (provider is not null && string.IsNullOrWhiteSpace(provider))
        {
            throw new AIConfigurationException("AI request provider cannot be empty.");
        }

        if (model is not null && string.IsNullOrWhiteSpace(model))
        {
            throw new AIConfigurationException("AI request model cannot be empty.");
        }

        if (scenario is not null && string.IsNullOrWhiteSpace(scenario))
        {
            throw new AIConfigurationException("AI request scenario cannot be empty.");
        }
    }

    private static void ValidateTimeout(TimeSpan? timeout)
    {
        if (timeout.HasValue && timeout.Value <= TimeSpan.Zero)
        {
            throw new AIConfigurationException("AI request timeout must be greater than 0 when provided.");
        }
    }
}
