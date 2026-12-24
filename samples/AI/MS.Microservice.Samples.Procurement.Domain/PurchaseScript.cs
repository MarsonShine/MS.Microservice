using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Procurement.Domain;

public sealed class PurchaseScript : IDecisionSource
{
    public const string NoOffer = "库存或含税总价不符合采购条件，请人工选择其他供应商。";

    public ValueTask<AgentProposal> DecideAsync(AgentContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Next(context));

    private static AgentProposal Next(AgentContext context)
    {
        var saved = PurchaseRules.LatestDraft(context);
        var draft = saved is null ? null : Draft.FromJson(saved.Value);
        var order = context.Writes.LastOrDefault(w => w.Tool == "submit-order");
        if (saved is not null && draft is not null && order is not null)
        {
            return new SubmitAnswer(PurchaseRules.Answer, [draft.QuoteStep, saved.Number, order.Number]);
        }

        if (draft is not null && context.Feedback is not null)
        {
            return new ReadTool("quote", draft.Quote.Supplier);
        }

        foreach (var supplier in new[] { "A", "B" })
        {
            var read = PurchaseRules.Latest(context, supplier);
            if (read is null)
            {
                return new ReadTool("quote", supplier);
            }

            if (read.Value is null || Quote.FromJson(read.Value) is not { } quote ||
                !PurchaseRules.Eligible(quote))
            {
                continue;
            }

            var current = draft?.Quote == quote;
            return new WriteTool(current ? "submit-order" : "save-draft", supplier);
        }

        return new RequestHelp(NoOffer);
    }
}
