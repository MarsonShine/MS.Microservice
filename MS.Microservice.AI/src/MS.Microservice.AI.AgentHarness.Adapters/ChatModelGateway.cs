using Microsoft.Extensions.AI;
using System.Net;
using System.Text.Json;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness.Adapters;

/// <summary>单次费用上界由宿主根据路由的上下文窗口、输出限制和价格给出。单价按每个 token 计算。</summary>
public sealed record ModelPricing(decimal MaxRequestCost, decimal InputPrice, decimal OutputPrice);

/// <summary>通过聊天服务提出下一步建议。每次只发送一个请求，由内核决定是否重试或更换响应格式。</summary>
public sealed class ChatModelGateway : IModelGateway
{
    private readonly IAIChatProvider provider;
    private readonly AIResolvedModel model;
    private readonly string instructions;
    private readonly ModelPricing? pricing;

    /// <summary>使用宿主提供的系统指令，为指定的聊天模型创建网关。</summary>
    /// <remarks>模型必须支持聊天，且提供商名称必须匹配。请将用户资料与系统指令分开。
    /// 网关已关闭模型路由的重试。宿主还需关闭传输层的自动重试和重定向。设置费用上限时，预估费用要涵盖输入和输出。</remarks>
    public ChatModelGateway(IAIChatProvider provider, AIResolvedModel model, string instructions, ModelPricing? pricing = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        if (!string.Equals(provider.Name, model.Provider, StringComparison.OrdinalIgnoreCase) ||
            model.Capability != AICapability.Chat)
        {
            throw new ArgumentException("请提供与聊天路由匹配的服务。", nameof(model));
        }

        if (pricing is { MaxRequestCost: < 0 } or { InputPrice: < 0 } or { OutputPrice: < 0 })
        {
            throw new ArgumentOutOfRangeException(nameof(pricing));
        }

        this.provider = provider;
        this.model = model with
        {
            MaxRetryAttempts = 0
        };
        this.instructions = instructions + "\n" + ModelProposal.Instructions;
        this.pricing = pricing;
    }

    public string Route => $"{model.Provider}/{model.Model}/{model.Scenario}";
    public decimal? MaxRequestCost => pricing?.MaxRequestCost;

    /// <summary>向聊天模型请求一次行动建议，返回解析结果和用量信息。</summary>
    /// <remarks>路由配置无效或输入过长时不会发送请求。若能读到响应但模型给出的动作格式不对，由内核决定是否让模型修正。</remarks>
    public async ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model.Provider) || string.IsNullOrWhiteSpace(model.Model) ||
            string.IsNullOrWhiteSpace(model.Scenario) || model.MaxOutputTokens is <= 0 ||
            model.Timeout <= TimeSpan.Zero || model.Timeout.TotalMilliseconds > uint.MaxValue - 1)
        {
            return new ModelReply(null, ModelFailure.Permanent) { WasSent = false };
        }

        var data = JsonSerializer.Serialize(new
        {
            input.Context.Goal,
            input.Tools,
            input.Context.Observations,
            Writes = input.Context.Writes.Select(w => new { w.Number, w.Tool, w.ToolVersion, w.Value }),
            input.Context.Feedback
        });
        if (data.Length + instructions.Length > 65_536)
        {
            return new ModelReply(null, ModelFailure.InputTooLarge) { WasSent = false };
        }

        ChatMessage[] messages = [new(ChatRole.System, instructions), new(ChatRole.User, data)];
        var options = new AIChatOptions
        {
            ResponseFormat = input.Format switch
            {
                ModelFormat.Schema => ChatResponseFormat.ForJsonSchema(ModelProposal.Schema, "agent_action"),
                ModelFormat.Json => ChatResponseFormat.Json,
                ModelFormat.Text => ChatResponseFormat.Text,
                _ => throw new ArgumentOutOfRangeException(nameof(input))
            }
        };

        ChatResponse reply;
        try
        {
            reply = await provider.GetResponseAsync(model, messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException error)
        {
            // 构造请求和读取响应都可能抛出 JsonException。只有拿到 HTTP 状态码，才能据此确认服务端收到了请求。
            return new ModelReply(null, ModelFailure.Permanent)
            {
                WasSent = error.Data[nameof(HttpStatusCode)] is HttpStatusCode ? true : null
            };
        }
        catch (AIException error)
        {
            var failure = error.ErrorCode == AIErrorCodes.UnsupportedResponseFormat
                ? ModelFailure.UnsupportedFormat
                : error.IsTransient ? ModelFailure.Transient : ModelFailure.Permanent;
            return new ModelReply(null, failure)
            {
                WasSent = error.StatusCode.HasValue || !string.IsNullOrWhiteSpace(error.ProviderRequestId) ? true : null
            };
        }

        var proposal = ModelProposal.Parse(reply.Text);
        // 缺失用量不能据以退费。只有完整且一致的计数才能写入内核的 Int32 预算。
        var inputTokens = reply.Usage?.InputTokenCount;
        var outputTokens = reply.Usage?.OutputTokenCount;
        var totalTokens = reply.Usage?.TotalTokenCount;
        if (inputTokens is > int.MaxValue or < 0 || outputTokens is > int.MaxValue or < 0 || totalTokens is > int.MaxValue or < 0)
        {
            return new ModelReply(null, ModelFailure.InvalidUsage) { WasSent = true };
        }
        var known = inputTokens is > 0 && outputTokens is > 0 && inputTokens + outputTokens == totalTokens;
        decimal? cost;
        try
        {
            cost = known && pricing is not null
                ? inputTokens * pricing.InputPrice + outputTokens * pricing.OutputPrice
                : null;
        }
        catch (OverflowException)
        {
            return new ModelReply(null, ModelFailure.InvalidUsage, (int?)totalTokens) { WasSent = true };
        }

        return new ModelReply(proposal, proposal is null ? ModelFailure.InvalidOutput : null,
            known ? (int?)totalTokens : null, cost)
        {
            WasSent = true
        };
    }
}