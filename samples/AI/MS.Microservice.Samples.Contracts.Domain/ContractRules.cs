using System.Text.Json;
using System.Text.Json.Serialization;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Contracts.Domain;

public sealed class ContractRules : IGoalVerifier
{
    public const string Goal = "核对主合同和补充协议，只建议付款期限。条款冲突时补查双方签署的确认函。";
    public const string Missing = "付款条款不完整，请法务补齐同一版本的主合同和补充协议。";
    public const string Conflict = "付款期限冲突，请法务核实双方签署的确认函。";
    public const string Unverified = "条款与原件不符或未签署，请法务核实当前版本。";

    // 即使天数正确，附带的其他修改也不能随建议一起通过。
    private static readonly JsonSerializerOptions AllowedFields = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>根据本次审核的合同原件，判断建议的付款天数是否有依据。</summary>
    /// <remarks>主合同和补充协议约定不同时，必须有已签署的确认函说明按哪份约定付款。</remarks>
    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate)
    {
        if (context.Goal != Goal || Parse(candidate.Answer) is not { } suggestion)
        {
            return new(GoalVerdict.Rejected, "只接受合同版本和建议的付款天数。");
        }

        if (context.Input is not { } input ||
            JsonSerializer.Deserialize<ContractFile>(input.Content) is not { } file ||
            file.Id != input.Reference.Id || file.Version != input.Reference.Version)
        {
            return new(GoalVerdict.NeedsHelp, Unverified);
        }

        if (suggestion.Version != file.Version)
        {
            return new(GoalVerdict.Rejected, "建议针对的合同版本与本次审核不符。");
        }

        if (file.Main is not { } main || file.Addendum is not { } addendum)
        {
            return new(GoalVerdict.NeedsHelp, Missing);
        }

        var conflict = main.Days != addendum.Days;
        string[] sections = conflict ? ["main", "addendum", "confirmation"] : ["main", "addendum"];
        if (CheckEvidence(context, candidate, file, sections) is { } problem)
        {
            return problem;
        }

        // 本例中确认函只能明确沿用哪一份约定。出现第三个期限时，要由法务判断是否另有变更。
        var days = conflict ? file.Confirmation?.Days : main.Days;
        if (days != main.Days && days != addendum.Days)
        {
            return new(GoalVerdict.NeedsHelp, Conflict);
        }

        return candidate.EvidenceSteps.Length == sections.Length && suggestion.PaymentDays == days
            ? new(GoalVerdict.Accepted)
            : new(GoalVerdict.Revise, "请重新核对付款天数，只引用决定本次期限的条款。");
    }

    // 忘了查条款或漏了引用，可以让模型补上。条款与原件不符、版本不对或缺少签名时，要交给法务核实。
    private static GoalVerification? CheckEvidence(AgentContext context, SubmitAnswer candidate,
        ContractFile file, string[] sections)
    {
        foreach (var section in sections)
        {
            var step = ClauseQuery.Latest(context, section);
            if (step is null)
            {
                return new(GoalVerdict.Revise, section == "confirmation"
                    ? "主合同与补充协议约定不同，请补查确认函。" : "请查齐主合同和补充协议。");
            }

            var original = file.Find(section);
            if (original is not { Signed: true, Days: > 0 } || original.Version != file.Version ||
                step.Value is null || PaymentClause.FromJson(step.Value) != original)
            {
                return new(GoalVerdict.NeedsHelp, section == "confirmation" ? Conflict : Unverified);
            }

            if (!candidate.EvidenceSteps.Contains(step.Number))
            {
                return new(GoalVerdict.Revise, "请引用本次查询取得的全部适用条款。");
            }
        }

        return null;
    }

    private static PaymentSuggestion? Parse(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PaymentSuggestion>(answer, AllowedFields);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
