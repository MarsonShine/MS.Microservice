using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Procurement.Domain;

public sealed class PurchaseScript : IDecisionSource
{
    public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Next(context));

    private static AgentProposal Next(AgentContext context)
    {
        var draft = PurchaseRules.LatestDraft(context);
        var order = context.Writes.LastOrDefault(w => w.Tool == "submit-order");
        if (draft is not null && order is not null)
        {
            var vendor = JsonSerializer.Deserialize<Draft>(draft.Value)!.Quote.Supplier;
            var source = PurchaseRules.Latest(context, vendor)!;
            return new SubmitAnswer(PurchaseRules.Answer, [source.Number, draft.Number, order.Number]);
        }

        if (draft is not null && context.Feedback is not null)
        {
            return new ReadTool("quote", JsonSerializer.Deserialize<Draft>(draft.Value)!.Quote.Supplier);
        }

        foreach (var supplier in new[] { "A", "B" })
        {
            var read = PurchaseRules.Latest(context, supplier);
            if (read is null)
            {
                return new ReadTool("quote", supplier);
            }

            if (read.Value is null || JsonSerializer.Deserialize<Quote>(read.Value) is not { } quote ||
                !PurchaseRules.Eligible(quote))
            {
                continue;
            }

            var current = draft is not null && JsonSerializer.Deserialize<Draft>(draft.Value)?.Quote == quote;
            return new WriteTool(current ? "submit-order" : "save-draft", supplier);
        }

        return new RequestHelp("库存或含税总价不符合采购条件，请人工选择其他供应商。");
    }
}
