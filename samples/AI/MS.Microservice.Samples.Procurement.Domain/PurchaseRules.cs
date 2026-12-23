using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Procurement.Domain;

public sealed record Quote(string Supplier, string Product, int Quantity, int Available, decimal TaxIncludedTotal, int Version)
{
    public static Quote? FromJson(string value) => JsonSerializer.Deserialize<Quote>(value);
}

public sealed record DraftRequest(int QuoteStep, Quote Quote)
{
    public static DraftRequest? FromJson(string value) => JsonSerializer.Deserialize<DraftRequest>(value);
}

public sealed record Draft(string Number, Quote Quote)
{
    public static Draft? FromJson(string value) => JsonSerializer.Deserialize<Draft>(value);

    /// <summary>保存草稿时实际采用的报价步号。成交后再询价，不能用新报价替代原始成交依据。</summary>
    public int QuoteStep
    {
        get; init;
    }
}

public sealed record Order(string Number, Guid OperationId, Draft Draft)
{
    public static Order? FromJson(string value) => JsonSerializer.Deserialize<Order>(value);
}

public sealed class PurchaseRules : IGoalVerifier
{
    public const string Product = "KB-87";
    public const int Quantity = 5;
    public const decimal Ceiling = 500m;
    public const string Goal = "采购 5 把 KB-87 键盘，含税总价不能超过 500 元。";
    public const string Answer = "采购完成";
    public const string Instructions = """
        采购 5 把 KB-87 键盘，含税总价不得超过 500 元。三个工具的参数都只能是供应商代号 A 或 B。
        用 quote 查询库存与报价。库存不足时可换供应商。用 save-draft 保存满足条件的报价，再用 submit-order 申请下单。
        版本变化后需要重新询价并更新草稿。只有拿到对应的订单回执才能回答“采购完成”，同时引用报价、草稿和订单的步骤编号。
        资料不足时请求人工帮助。不要将草稿或审批当成订单。
        """;

    public static bool Eligible(Quote quote) =>
        quote.Supplier is "A" or "B" && quote.Product == Product && quote.Quantity == Quantity &&
        quote.Available >= Quantity && quote.TaxIncludedTotal is > 0 and <= Ceiling && quote.Version > 0;

    public static ToolObservation? Latest(AgentContext context, string supplier) =>
        context.Observations.LastOrDefault(o => o.Request == new ReadTool("quote", supplier));

    public static WriteObservation? LatestDraft(AgentContext context) =>
        context.Writes.LastOrDefault(w => w.Tool == "save-draft");

    /// <summary>根据供应商最近一次报价，准备保存草稿或提交订单所需的数据。</summary>
    /// <remarks>报价不符合采购要求时返回 null。下单时还要有已保存的草稿，且草稿采用的报价必须与这次报价一致。</remarks>
    public static WritePlan? Prepare(AgentContext context, string supplier, bool submitting)
    {
        var step = Latest(context, supplier);
        if (context.Goal != Goal || step?.Value is null ||
            Quote.FromJson(step.Value) is not { } quote ||
            quote.Supplier != supplier || !Eligible(quote))
        {
            return null;
        }

        var version = $"v{quote.Version}";
        var preview = $"供应商 {supplier}，{quote.Quantity} 把 {quote.Product}，含税总价 {quote.TaxIncludedTotal:0.00} 元，报价 {version}";
        if (!submitting)
        {
            var request = new DraftRequest(step.Number, quote);
            return new WritePlan($"draft/{supplier}/{version}", supplier, version, JsonSerializer.Serialize(request), preview);
        }

        var saved = LatestDraft(context);
        if (saved is null || Draft.FromJson(saved.Value) is not { } draft || draft.Quote != quote)
        {
            return null;
        }

        return new WritePlan($"order/{draft.Number}/{supplier}/{version}", draft.Number, version, saved.Value, preview);
    }

    /// <summary>核对订单回执、已保存的草稿和当时的报价，判断采购是否完成。</summary>
    /// <remarks>必须能从回执追溯到经过审批的订单。成交后即使查到了新价格，也要引用草稿当时采用的那次报价。</remarks>
    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate)
    {
        var submitted = context.Writes.LastOrDefault(w => w.Tool == "submit-order");
        var saved = LatestDraft(context);
        if (context.Goal != Goal || candidate.Answer != Answer || submitted?.ApprovalId is null || saved is null)
        {
            return new(GoalVerdict.Revise, "请引用经过审批并已确认提交的订单，只有草稿不能证明采购完成。");
        }

        var order = Order.FromJson(submitted.Value);
        var draft = Draft.FromJson(saved.Value);
        if (order is null || draft is null || string.IsNullOrWhiteSpace(order.Number) ||
            string.IsNullOrWhiteSpace(draft.Number) || submitted.ApprovalId == Guid.Empty || submitted.OperationId == Guid.Empty ||
            order.OperationId != submitted.OperationId || order.Draft != draft || !Eligible(draft.Quote))
        {
            return new(GoalVerdict.Rejected, "订单与已保存的草稿不一致或超出采购限制。");
        }

        var step = context.Observations.FirstOrDefault(item => item.Number == draft.QuoteStep);
        if (step?.Value is null || step.Request != new ReadTool("quote", draft.Quote.Supplier) ||
            Quote.FromJson(step.Value) != draft.Quote || step.Number >= saved.Number ||
            saved.Number >= submitted.Number || candidate.EvidenceSteps.Length != 3 ||
            !candidate.EvidenceSteps.Contains(step.Number) || !candidate.EvidenceSteps.Contains(saved.Number) ||
            !candidate.EvidenceSteps.Contains(submitted.Number))
        {
            return new(GoalVerdict.Revise, "请同时引用同一版本的报价、草稿和订单回执。");
        }

        return new(GoalVerdict.Accepted);
    }
}
