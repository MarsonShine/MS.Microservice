using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Contracts.Domain;

/// <summary>主合同、补充协议和确认函按同一合同版本归档。审核建议只能涉及付款期限。</summary>
public sealed record ContractFile(
    string Id,
    string Version,
    PaymentClause? Main,
    PaymentClause? Addendum,
    PaymentClause? Confirmation,
    decimal Amount,
    string Signer,
    string Body,
    string InternalNote)
{
    public PaymentClause? Find(string section) => section switch
    {
        "main" => Main,
        "addendum" => Addendum,
        "confirmation" => Confirmation,
        _ => null
    };
}

public sealed record PaymentClause(string Version, string Reference, int Days, bool Signed, string? Note = null)
{
    public static PaymentClause FromJson(string value) =>
        JsonSerializer.Deserialize<PaymentClause>(value) ?? throw new JsonException("缺少付款条款。");

    // 只允许模型看到条款编号、版本和天数。签署状态由验收器核实，附注中可能夹带无关指令。
    public static string ForModel(string value)
    {
        var clause = FromJson(value);
        return JsonSerializer.Serialize(new ClauseFacts(clause.Version, clause.Reference, clause.Days));
    }
}

internal sealed record ClauseFacts(string Version, string Reference, int Days);

public sealed record ClauseQuery(string Section, string Field)
{
    public const string Tool = "clause";
    public const string Payment = "PaymentDays";

    public static ReadTool Read(string section) => new(Tool, JsonSerializer.Serialize(new ClauseQuery(section, Payment)));

    internal static ToolObservation? Latest(AgentContext context, string section)
    {
        var request = Read(section);
        return context.Observations.LastOrDefault(item => item.Request == request);
    }

    public static ClauseQuery FromJson(string value) =>
        JsonSerializer.Deserialize<ClauseQuery>(value) ?? throw new JsonException("缺少条款查询条件。");
}

public sealed record PaymentSuggestion(string Version, int PaymentDays);
