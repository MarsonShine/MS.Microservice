using Microsoft.Extensions.AI;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

internal static class ChatResult
{
    internal static ChatResponse Response(string provider, string model, string? requestId, string? responseId,
        string text, string? finish, UsageDetails? usage) => new(new ChatMessage(ChatRole.Assistant, text))
        {
            ModelId = model,
            ResponseId = responseId,
            FinishReason = finish is null ? null : new ChatFinishReason(finish),
            Usage = usage,
            AdditionalProperties = Metadata(provider, requestId)
        };

    internal static ChatResponseUpdate Update(string provider, string model, string? requestId, string? responseId,
        string? text = null, string? finish = null, UsageDetails? usage = null)
    {
        var update = new ChatResponseUpdate
        {
            Role = ChatRole.Assistant,
            ModelId = model,
            ResponseId = responseId,
            FinishReason = finish is null ? null : new ChatFinishReason(finish),
            AdditionalProperties = Metadata(provider, requestId)
        };
        if (!string.IsNullOrEmpty(text))
        {
            update.Contents.Add(new TextContent(text));
        }
        if (usage is not null)
        {
            update.Contents.Add(new UsageContent(usage));
        }
        return update;
    }

    internal static AdditionalPropertiesDictionary Metadata(string provider, string? requestId) => new()
    {
        [AIChatMetadata.Provider] = provider,
        [AIChatMetadata.ProviderRequestId] = requestId
    };
}
