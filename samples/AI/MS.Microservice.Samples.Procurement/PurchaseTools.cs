using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Procurement.Domain;

namespace MS.Microservice.Samples.Procurement;

public enum Fault
{
    None,
    LoseDraftReceipt,
    LoseOrderReceipt,
    LookupUnavailable
}

internal sealed class QuoteTool(SimulatedSupplier supplier) : IReadOnlyTool
{
    public string Name => "quote";

    public ValueTask<string?> ReadAsync(string query, CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>(JsonSerializer.Serialize(supplier.GetQuote(query)));
}

internal sealed class PurchaseWriter(
    SimulatedSupplier supplier,
    bool submitting,
    Fault fault,
    Action? afterSubmit) : IWriteHandler
{
    public WritePlan? Prepare(AgentContext context, string argument) =>
        PurchaseRules.Prepare(context, argument, submitting);

    // 在供应商记账后再模拟进程退出或丢失回执，才能复现“订单已生成，采购人却没收到回复”的情况。
    public ValueTask<WriteReceipt> ExecuteAsync(WriteRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var receipt = supplier.Execute(request);
        if (receipt.Outcome == WriteOutcome.Confirmed)
        {
            if (submitting)
            {
                afterSubmit?.Invoke();
            }

            var loseReceipt = submitting ? Fault.LoseOrderReceipt : Fault.LoseDraftReceipt;
            if (fault == loseReceipt)
            {
                throw new TimeoutException("模拟供应商已写入，但调用方没有收到回执。");
            }
        }

        return ValueTask.FromResult(receipt);
    }

    public ValueTask<WriteReceipt> LookupAsync(WriteRequest request, CancellationToken token) =>
        ValueTask.FromResult(fault == Fault.LookupUnavailable
            ? new WriteReceipt(request.OperationId, request.Digest(), WriteOutcome.Unknown)
            : supplier.Lookup(request));

    // 核对草稿时，要同时检查报价和询价的步号。核对订单时，还要确认操作键和整份草稿都与原请求一致。
    public bool Matches(WriteRequest request, string value)
    {
        if (submitting)
        {
            var order = Order.FromJson(value);
            return order is not null && order.OperationId == request.OperationId &&
                order.Draft == Draft.FromJson(request.Plan.Payload);
        }

        var draft = Draft.FromJson(value);
        var expected = DraftRequest.FromJson(request.Plan.Payload);
        return draft is not null && expected is not null && draft.QuoteStep == expected.QuoteStep &&
            draft.Quote == expected.Quote;
    }
}

internal sealed class OrderApproval(SimulatedSupplier supplier, AgentIdentity manager) : IApprovalGate
{
    public bool CanApprove(AgentIdentity reviewer, WriteRequest request) =>
        reviewer == manager && request.Scope.Domain == ProcurementDemo.DomainName && request.Tool == "submit-order";

    public ValueTask<TargetVerdict> CheckTargetAsync(WriteRequest request, CancellationToken token) =>
        ValueTask.FromResult(supplier.Check(request));
}
