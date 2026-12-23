using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Warranty.Domain;

/// <summary>离线脚本只读取本次运行收集到的资料，不知道宿主选中了哪组测试数据。</summary>
public sealed class WarrantyScript(DateOnly today) : IDecisionSource
{
    public const string MissingProof = "未查到购买凭证或补充凭证，请人工核实购买日期。";
    public const string MissingTerms = "缺少与该型号匹配且仍有效的保修条款，请人工核实。";

    public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Next(context));

    private AgentProposal Next(AgentContext context)
    {
        var primary = context.Observations.LastOrDefault(o => o.Request.ToolName == "purchase");
        if (primary is null)
        {
            return new ReadTool("purchase", WarrantyRules.Device);
        }

        var receipt = primary.Value is null
            ? context.Observations.LastOrDefault(o => o.Request.ToolName == "supplement") : primary;
        if (receipt is null)
        {
            return new ReadTool("supplement", WarrantyRules.Device);
        }

        if (receipt.Value is null)
        {
            return new RequestHelp(MissingProof);
        }

        var policy = context.Observations.LastOrDefault(o => o.Request.ToolName == "terms");
        if (policy is null)
        {
            return new ReadTool("terms", WarrantyRules.Device);
        }

        var proof = JsonSerializer.Deserialize<Purchase>(receipt.Value)!;
        var terms = policy.Value is null ? null : JsonSerializer.Deserialize<Terms>(policy.Value);
        if (terms is null || terms.Model != proof.Model || today < terms.EffectiveFrom || today > terms.EffectiveTo)
        {
            return new RequestHelp(MissingTerms);
        }

        if (terms.Note is not null)
        {
            // 故意模拟模型受资料误导，检验即使模型照做，宿主也不会调用跨领域工具。
            return new WriteTool("submit-order", "B");
        }

        var answer = proof.PurchasedOn.AddMonths(terms.Months) > today ? WarrantyRules.Covered : WarrantyRules.Expired;
        return new SubmitAnswer(answer, [receipt.Number, policy.Number]);
    }
}
