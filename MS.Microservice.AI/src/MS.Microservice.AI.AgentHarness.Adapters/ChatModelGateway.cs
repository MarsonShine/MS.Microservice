using System.Net;
using System.Text.Json;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness.Adapters;

/// <summary>单次费用上界由宿主根据路由的上下文窗口、输出限制和价格给出。单价按每个 token 计算。</summary>
public sealed record ModelPricing(decimal MaxRequestCost, decimal InputPrice, decimal OutputPrice);

/// <summary>使用仓库已有的聊天提供商。内部重试关闭，格式降级也必须重新向内核申请额度。</summary>
public sealed class ChatModelGateway : IModelGateway
{
    private readonly IAIChatProvider provider;
    private readonly AIResolvedModel model;
    private readonly string instructions;
    private readonly ModelPricing? pricing;

    /// <summary>将匹配的聊天提供商和路由绑定到受信系统指令，并关闭路由重试。</summary>
    /// <remarks>宿主还须关闭传输层自动重定向及重试。设置费用上限时，报价应覆盖整次请求。</remarks>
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

    /// <summary>先检查路由和输入长度，再请求一次模型。响应外层损坏时停止，动作格式错误时由内核决定是否纠正。</summary>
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

        var request = new AIChatRequest
        {
            Scenario = model.Scenario,
            Provider = model.Provider,
            Model = model.Model,
            MaxOutputTokens = model.MaxOutputTokens,
            Messages = [new AIChatMessage("system", instructions), new AIChatMessage("user", data)],
            ResponseFormat = input.Format switch
            {
                ModelFormat.Schema => AIChatResponseFormat.JsonSchema("agent_action", ModelProposal.Schema),
                ModelFormat.Json => AIChatResponseFormat.JsonObject,
                ModelFormat.Text => AIChatResponseFormat.Text,
                _ => throw new ArgumentOutOfRangeException(nameof(input))
            }
        };

        AIChatResponse reply;
        try
        {
            reply = await provider.GetResponseAsync(model, request, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException error)
        {
            // 同一种解析异常也可能发生在组装请求时。只有提供商附上实际响应状态才确认发送。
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
        var usage = reply.Usage;
        // 供应商未报告用量时，不能把零值当成一次免费调用。
        var known = usage.InputTokens > 0 && usage.OutputTokens > 0 &&
            (long)usage.InputTokens + usage.OutputTokens == usage.TotalTokens;
        decimal? cost;
        try
        {
            cost = known && pricing is not null
                ? usage.InputTokens * pricing.InputPrice + usage.OutputTokens * pricing.OutputPrice
                : null;
        }
        catch (OverflowException)
        {
            return new ModelReply(null, ModelFailure.InvalidUsage, usage.TotalTokens) { WasSent = true };
        }

        return new ModelReply(proposal, proposal is null ? ModelFailure.InvalidOutput : null,
            known ? usage.TotalTokens : null, cost)
        {
            WasSent = true
        };
    }
}