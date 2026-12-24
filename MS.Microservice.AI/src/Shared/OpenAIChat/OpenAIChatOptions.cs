using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using MS.Microservice.AI.Abstractions;
using ChatCall = MS.Microservice.AI.Core.ChatCompletionsProviderBase.ChatCall;

namespace MS.Microservice.AI.OpenAI;

/// <summary>为 Chat Completions 和 Responses 构建共用的聊天选项，保留各协议已设置的原生参数。</summary>
internal static class OpenAIChatOptions
{
#pragma warning disable SCME0001
    // patch 必须来自传入的 nativeOptions。MEAI 会取回这个对象，SDK 序列化它时才会应用补丁。
    internal static ChatOptions Create(ChatCall call, object nativeOptions, ref JsonPatch patch)
    {
        if (call.Messages.Any(message => message.Role != ChatRole.System && message.Role != ChatRole.User &&
            message.Role != ChatRole.Assistant && message.Role.Value != "developer"))
        {
            throw new AIConfigurationException($"{call.ProviderName} chat only supports system, developer, user and assistant text messages.");
        }

        // SDK 采样属性只接受 float。配置中的 double 可能在转换时越过边界，例如 1.99999999 会变为 2。
        if (call.Model.Temperature is { } temperature && (float)temperature != temperature)
        {
            patch.Set("$.temperature"u8, temperature);
        }
        if (call.Model.TopP is { } topP && (float)topP != topP)
        {
            patch.Set("$.top_p"u8, topP);
        }

        var model = call.Model;
        return new ChatOptions
        {
            Temperature = (float?)model.Temperature,
            TopP = (float?)model.TopP,
            MaxOutputTokens = model.MaxOutputTokens,
            // 结构化输出降级到文本时，省略上游拒绝的格式字段。
            ResponseFormat = call.Request.ResponseFormat is ChatResponseFormatText ? null : call.Request.ResponseFormat,
            RawRepresentationFactory = _ => nativeOptions
        };
    }
#pragma warning restore SCME0001
}
