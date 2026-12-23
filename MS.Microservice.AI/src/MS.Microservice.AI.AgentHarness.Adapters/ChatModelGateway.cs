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

    public async ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
    {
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
            return new ModelReply(null, ModelFailure.InputTooLarge);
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

        try
        {
            var reply = await provider.GetResponseAsync(model, request, cancellationToken).ConfigureAwait(false);
            var proposal = ModelProposal.Parse(reply.Text);
            var usage = reply.Usage;
            // 供应商未报告用量时，不能把零值当成一次免费调用。
            var known = usage.InputTokens > 0 && usage.OutputTokens > 0 &&
                (long)usage.InputTokens + usage.OutputTokens == usage.TotalTokens;
            decimal? cost = known && pricing is not null
                ? usage.InputTokens * pricing.InputPrice + usage.OutputTokens * pricing.OutputPrice
                : null;
            return new ModelReply(proposal, proposal is null ? ModelFailure.InvalidOutput : null,
                known ? usage.TotalTokens : null, cost);
        }
        catch (JsonException)
        {
            // 响应外层已损坏，无法确认用量。只有成功解包后的动作格式错误才交给模型纠正。
            return new ModelReply(null, ModelFailure.Permanent);
        }
        catch (AIException exception) when (exception.ErrorCode == AIErrorCodes.UnsupportedResponseFormat)
        {
            return new ModelReply(null, ModelFailure.UnsupportedFormat);
        }
        catch (AIException exception)
        {
            return new ModelReply(null, exception.IsTransient ? ModelFailure.Transient : ModelFailure.Permanent);
        }
    }
}
