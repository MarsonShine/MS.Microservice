using Microsoft.Extensions.AI;
using System;
using FluentAssertions;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.Core;
using Xunit;

namespace MS.Microservice.AI.Core.Tests;

public sealed class AIRequestValidatorTests
{
    [Fact]
    public void ValidateChatRequest_ShouldRejectStructuredFormatForStreaming()
    {
        var request = new AIChatOptions
        {
            ResponseFormat = ChatResponseFormat.Json,
        };

        Action action = () => AIRequestValidator.ValidateChatRequest(
            [new(ChatRole.User, "hello")], request,
            isStreaming: true);

        action.Should().Throw<AIConfigurationException>()
            .WithMessage("*not supported for streaming*");
    }

    [Fact]
    public void ValidateChatRequest_ShouldThrow_WhenMessagesAreEmpty()
    {
        ChatMessage[] request = [];

        Action action = () => AIRequestValidator.ValidateChatRequest(request);

        action.Should().Throw<AIConfigurationException>()
            .WithMessage("*at least one message*");
    }

    [Fact]
    public void ValidateChatRequest_ShouldThrow_WhenMessageRoleIsEmpty()
    {
        ChatMessage[] request = [new(default, "hello")];

        Action action = () => AIRequestValidator.ValidateChatRequest(request);

        action.Should().Throw<AIConfigurationException>()
            .WithMessage("*index 0*role*");
    }

    [Fact]
    public void ValidateChatRequest_ShouldThrow_WhenMessageContentIsEmpty()
    {
        ChatMessage[] request = [new(ChatRole.User, "")];

        Action action = () => AIRequestValidator.ValidateChatRequest(request);

        action.Should().Throw<AIConfigurationException>()
            .WithMessage("*index 0*content*");
    }

    [Fact]
    public void ValidateChatRequest_ShouldThrow_WhenCharacterLimitIsExceeded()
    {
        ChatMessage[] request = [new(ChatRole.User, "abcd")];
        var limits = new AIPayloadLimitOptions { MaxChatCharacters = 3, MaxStreamingChatCharacters = 2 };

        Action normal = () => AIRequestValidator.ValidateChatRequest(request, payloadLimits: limits);
        Action streaming = () => AIRequestValidator.ValidateChatRequest(request, payloadLimits: limits, isStreaming: true);

        normal.Should().Throw<AIConfigurationException>().WithMessage("*configured limit*");
        streaming.Should().Throw<AIConfigurationException>().WithMessage("*configured limit*");
    }

    [Fact]
    public void ValidateChatRequest_ShouldThrow_WhenNumericFieldsAreInvalid()
    {
        var request = new AIChatOptions
        {
            Temperature = -0.1f
        };

        Action temperature = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        temperature.Should().Throw<AIConfigurationException>().WithMessage("*temperature*");

        request = new AIChatOptions
        {
            Temperature = 0.5f,
            TopP = 1.1f
        };
        Action topP = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        topP.Should().Throw<AIConfigurationException>().WithMessage("*top_p*");

        request = new AIChatOptions
        {
            TopP = 0.5f,
            MaxOutputTokens = 0
        };
        Action maxOutput = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        maxOutput.Should().Throw<AIConfigurationException>().WithMessage("*max output tokens*");

        request = new AIChatOptions
        {
            MaxOutputTokens = 16,
            Timeout = TimeSpan.Zero
        };
        Action timeout = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        timeout.Should().Throw<AIConfigurationException>().WithMessage("*timeout*");
    }

    [Fact]
    public void ValidateChatRequest_ShouldThrow_WhenOptionalStringsAreWhitespace()
    {
        var request = new AIChatOptions
        {
            Provider = " "
        };

        Action provider = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        provider.Should().Throw<AIConfigurationException>().WithMessage("*provider*");

        request = new AIChatOptions
        {
            Provider = "openai",
            ModelId = " "
        };
        Action model = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        model.Should().Throw<AIConfigurationException>().WithMessage("*model*");

        request = new AIChatOptions
        {
            ModelId = "gpt-4o-mini",
            Scenario = " "
        };
        Action scenario = () => AIRequestValidator.ValidateChatRequest([new(ChatRole.User, "hello")], request);
        scenario.Should().Throw<AIConfigurationException>().WithMessage("*scenario*");
    }

    [Fact]
    public void ValidateTtsRequest_ShouldThrow_WhenFieldsAreInvalid()
    {
        var limits = new AIPayloadLimitOptions { MaxTextCharacters = 2 };
        var request = new AITtsRequest { Input = "abc" };

        Action inputLimit = () => AIRequestValidator.ValidateTtsRequest(request, limits);
        inputLimit.Should().Throw<AIConfigurationException>().WithMessage("*configured limit*");

        request = new AITtsRequest { Input = "ok", Voice = " " };
        Action voice = () => AIRequestValidator.ValidateTtsRequest(request);
        voice.Should().Throw<AIConfigurationException>().WithMessage("*voice*");

        request = request with
        {
            Voice = "alloy",
            ResponseFormat = " "
        };
        Action format = () => AIRequestValidator.ValidateTtsRequest(request);
        format.Should().Throw<AIConfigurationException>().WithMessage("*response format*");

        request = request with
        {
            ResponseFormat = "mp3",
            Speed = 0
        };
        Action speed = () => AIRequestValidator.ValidateTtsRequest(request);
        speed.Should().Throw<AIConfigurationException>().WithMessage("*speed*");
    }

    [Fact]
    public void ValidateAsrRequest_ShouldThrow_WhenAudioIsMissingOrTooLarge()
    {
        var emptyAudio = new AIBinaryContent { Content = [], ContentType = "audio/wav" };
        var request = new AIAsrRequest { Audio = emptyAudio };

        Action missing = () => AIRequestValidator.ValidateAsrRequest(request);
        missing.Should().Throw<AIConfigurationException>().WithMessage("*binary content*");

        var largeAudio = new AIBinaryContent { Content = new byte[5], ContentType = "audio/wav" };
        request = new AIAsrRequest { Audio = largeAudio };
        var limits = new AIPayloadLimitOptions { MaxAudioBytes = 4 };

        Action tooLarge = () => AIRequestValidator.ValidateAsrRequest(request, limits);
        tooLarge.Should().Throw<AIConfigurationException>().WithMessage("*configured limit*");
    }

    [Fact]
    public void ValidateImageGenerationRequest_ShouldThrow_WhenFieldsAreInvalid()
    {
        var request = new AIImageGenerationRequest { Prompt = " ", Count = 1 };

        Action prompt = () => AIRequestValidator.ValidateImageGenerationRequest(request);
        prompt.Should().Throw<AIConfigurationException>().WithMessage("*include a prompt*");

        request = new AIImageGenerationRequest { Prompt = "draw", Count = 0 };
        Action count = () => AIRequestValidator.ValidateImageGenerationRequest(request);
        count.Should().Throw<AIConfigurationException>().WithMessage("*count*");

        request = request with
        {
            Count = 1,
            Size = " "
        };
        Action size = () => AIRequestValidator.ValidateImageGenerationRequest(request);
        size.Should().Throw<AIConfigurationException>().WithMessage("*size*");
    }

    [Fact]
    public void ValidateImageEditRequest_ShouldThrow_WhenPromptIsEmpty()
    {
        var request = new AIImageEditRequest
        {
            Prompt = " ",
            Image = new AIBinaryContent { Content = [1], ContentType = "image/png" },
        };

        Action prompt = () => AIRequestValidator.ValidateImageEditRequest(request);
        prompt.Should().Throw<AIConfigurationException>().WithMessage("*include a prompt*");
    }

    [Fact]
    public void ValidateImageEditRequest_ShouldPass_WhenBinaryImageIsProvided()
    {
        var request = new AIImageEditRequest
        {
            Prompt = "edit",
            Image = new AIBinaryContent { Content = [1, 2, 3], ContentType = "image/png" },
        };

        Action action = () => AIRequestValidator.ValidateImageEditRequest(request);
        action.Should().NotThrow();
    }

    [Fact]
    public void ValidateImageEditRequest_ShouldThrow_WhenBinaryImageIsEmpty()
    {
        var request = new AIImageEditRequest
        {
            Prompt = "edit",
            Image = new AIBinaryContent { Content = [], ContentType = "image/png" },
        };

        Action image = () => AIRequestValidator.ValidateImageEditRequest(request);
        image.Should().Throw<AIConfigurationException>().WithMessage("*binary content*");
    }

    [Fact]
    public void ValidateImageEditRequest_ShouldThrow_WhenBinaryImageExceedsLimit()
    {
        var request = new AIImageEditRequest
        {
            Prompt = "edit",
            Image = new AIBinaryContent { Content = [1, 2, 3, 4, 5], ContentType = "image/png" },
        };
        var limits = new AIPayloadLimitOptions { MaxImageBytes = 4 };

        Action imageLimit = () => AIRequestValidator.ValidateImageEditRequest(request, limits);
        imageLimit.Should().Throw<AIConfigurationException>().WithMessage("*configured limit*");
    }

    [Fact]
    public void ValidateImageEditRequest_ShouldThrow_WhenMaskIsEmpty()
    {
        var request = new AIImageEditRequest
        {
            Prompt = "edit",
            Image = new AIBinaryContent { Content = [1], ContentType = "image/png" },
            Mask = new AIBinaryContent { Content = [], ContentType = "image/png" },
        };

        Action mask = () => AIRequestValidator.ValidateImageEditRequest(request);
        mask.Should().Throw<AIConfigurationException>().WithMessage("*mask*binary content*");
    }
}
