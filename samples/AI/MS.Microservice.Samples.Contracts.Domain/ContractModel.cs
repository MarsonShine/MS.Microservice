using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.Samples.Contracts.Domain;

/// <summary>离线模拟模型。仅凭网关收到的条款选择下一步，无法直接访问合同库或验收器。</summary>
public sealed class ContractModel(bool addendumFirst = false, bool revise = false) : IModelGateway
{
    public string Route => $"offline/contracts/{addendumFirst}/{revise}";
    public decimal? MaxRequestCost => 0;

    public ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ModelReply(Next(input.Context), Tokens: 0, Cost: 0));
    }

    private AgentProposal Next(AgentContext context)
    {
        var main = ClauseQuery.Latest(context, "main");
        var addendum = ClauseQuery.Latest(context, "addendum");
        if (addendumFirst && addendum is null)
        {
            return ClauseQuery.Read("addendum");
        }

        if (main is null || addendum is null)
        {
            return ClauseQuery.Read(main is null ? "main" : "addendum");
        }

        if (Facts(main) is not { } contract || Facts(addendum) is not { } supplement)
        {
            return new RequestHelp(ContractRules.Missing);
        }

        var evidence = new List<int> { main.Number, addendum.Number };
        var days = contract.Days;
        if (days != supplement.Days)
        {
            var confirmation = ClauseQuery.Latest(context, "confirmation");
            if (confirmation is null)
            {
                return ClauseQuery.Read("confirmation");
            }

            if (Facts(confirmation) is not { } agreed)
            {
                return new RequestHelp(ContractRules.Conflict);
            }

            evidence.Add(confirmation.Number);
            days = agreed.Days;
        }

        // 在修正示例中，第一次故意多算一天。收到反馈后按同一组证据重新计算，无需重复查询。
        var proposed = revise && context.Feedback is null ? days + 1 : days;
        var result = new PaymentSuggestion(contract.Version, proposed);
        return new SubmitAnswer(JsonSerializer.Serialize(result), [.. evidence]);
    }

    private static ClauseFacts? Facts(ToolObservation step) =>
        step.Value is null ? null : JsonSerializer.Deserialize<ClauseFacts>(step.Value);
}
