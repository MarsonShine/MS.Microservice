using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Procurement.Domain;

namespace MS.Microservice.Samples.Procurement;

public sealed record BusinessSummary(
    decimal QuoteTotal, int QuoteVersion, int DraftCount, int OrderCount,
    int DraftCalls, int SubmitCalls, decimal? OrderedTotal, bool CanSubmit);

/// <summary>模拟供应商独立提交业务记录。即使宿主在收到回执前退出，下一个进程也可以按原操作键查到这笔业务。</summary>
public sealed class SimulatedSupplier
{
    private readonly string file;
    private readonly string revocation;
    private readonly string disabled;
    private static readonly Quote OutOfStock = new("A", PurchaseRules.Product, PurchaseRules.Quantity, 0, 450m, 1);

    public SimulatedSupplier(string directory)
    {
        file = Path.Combine(Directory.CreateDirectory(directory).FullName, "supplier.json");
        disabled = Path.Combine(directory, "buyer.disabled");
        revocation = Path.Combine(directory, "submit.revoked");
    }

    public BusinessSummary Inspect()
    {
        var state = Read();
        return new BusinessSummary(state.Current.TaxIncludedTotal, state.Current.Version,
            state.Draft is null ? 0 : 1, state.Order is null ? 0 : 1,
            state.DraftCalls, state.SubmitCalls, state.Order?.Draft.Quote.TaxIncludedTotal, CanSubmit);
    }

    public Quote GetQuote(string supplier) => supplier switch
    {
        "A" => OutOfStock,
        "B" => Read().Current,
        _ => throw new ArgumentException("没有这家供应商。", nameof(supplier))
    };

    public void Reprice(decimal amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        Commit(state =>
        {
            state.Current = state.Current with
            {
                TaxIncludedTotal = amount,
                Version = state.Current.Version + 1
            };
            return true;
        });
    }

    // 查看回放只需要当前授权和快照。模拟权限单独保存，供应商账本离线时仍能查阅历史。
    public bool CanRun => !File.Exists(disabled);
    public bool CanSubmit => CanRun && !File.Exists(revocation);
    public void DisableBuyer() => File.WriteAllText(disabled, "disabled");
    public void Revoke() => File.WriteAllText(revocation, "revoked");

    // 报价或草稿变了，可以更新草稿后重新申请。若已经下单、报价不再合格或采购人已无权限，就直接拒绝。
    internal TargetVerdict Check(WriteRequest request) => Check(Read(), request);

    private TargetVerdict Check(Ledger state, WriteRequest request)
    {
        if (!CanSubmit || state.Order is not null || !PurchaseRules.Eligible(state.Current))
        {
            return TargetVerdict.Blocked;
        }

        var draft = Draft.FromJson(request.Plan.Payload);
        return draft is not null && state.Draft == draft && draft.Quote == state.Current &&
            draft.Number == request.Plan.Target ? TargetVerdict.Current : TargetVerdict.Changed;
    }

    // 审批后查过一次报价，到下单时价格仍可能变化。最后一次比价和写订单必须在同一把锁内完成。
    internal WriteReceipt Execute(WriteRequest request) => Commit(state =>
    {
        var submitting = request.Tool == "submit-order";
        if (submitting)
        {
            state.SubmitCalls++;
        }
        else
        {
            state.DraftCalls++;
        }

        var digest = request.Digest();
        if (state.Receipts.TryGetValue(request.OperationId, out var previous))
        {
            // 即使用了同一个操作键，请求内容不同也不能返回之前的成功回执。
            return previous.RequestDigest == digest ? previous
                : new WriteReceipt(request.OperationId, digest, WriteOutcome.Rejected);
        }

        WriteReceipt result;
        if (submitting)
        {
            var verdict = Check(state, request);
            if (verdict != TargetVerdict.Current)
            {
                var outcome = verdict == TargetVerdict.Changed ? WriteOutcome.TargetChanged : WriteOutcome.Rejected;
                return new WriteReceipt(request.OperationId, digest, outcome);
            }

            state.Order = new Order("O-1", request.OperationId, state.Draft!);
            result = new WriteReceipt(request.OperationId, digest, WriteOutcome.Confirmed, JsonSerializer.Serialize(state.Order));
        }
        else
        {
            var draft = DraftRequest.FromJson(request.Plan.Payload);
            if (request.Tool != "save-draft" || draft is not { QuoteStep: > 0 } || draft.Quote != state.Current ||
                !PurchaseRules.Eligible(draft.Quote) || state.Order is not null)
            {
                return new WriteReceipt(request.OperationId, digest, WriteOutcome.Rejected);
            }

            state.Draft = new Draft("D-1", draft.Quote)
            {
                QuoteStep = draft.QuoteStep
            };
            result = new WriteReceipt(request.OperationId, digest, WriteOutcome.Confirmed, JsonSerializer.Serialize(state.Draft));
        }

        state.Receipts.Add(request.OperationId, result);
        return result;
    });

    // 账本里暂时没有回执，可能是原请求还在处理中。返回 Unknown，避免调用方误以为可以重新下单。
    internal WriteReceipt Lookup(WriteRequest request)
    {
        var ledger = Read();
        return ledger.Receipts.TryGetValue(request.OperationId, out var found)
            ? found : new WriteReceipt(request.OperationId, request.Digest(), WriteOutcome.Unknown);
    }

    private Ledger Read()
    {
        if (!File.Exists(file))
        {
            return new Ledger();
        }

        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<Ledger>(input) ?? throw new InvalidDataException("供应商记录损坏。");
    }

    // 供应商把业务记录和回执一起保存，独立于任务快照。这样即使宿主随后退出，重启后仍能查到这笔业务。
    private T Commit<T>(Func<Ledger, T> apply)
    {
        using var lease = new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var state = Read();
        var result = apply(state);
        var temporary = file + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, state);
            output.Flush(flushToDisk: true);
        }

        File.Move(temporary, file, overwrite: true);
        return result;
    }

    private sealed class Ledger
    {
        public Quote Current { get; set; } = new("B", PurchaseRules.Product, PurchaseRules.Quantity, 8, 480m, 1);
        public Draft? Draft
        {
            get; set;
        }
        public Order? Order
        {
            get; set;
        }
        public int DraftCalls
        {
            get; set;
        }
        public int SubmitCalls
        {
            get; set;
        }
        public Dictionary<Guid, WriteReceipt> Receipts { get; init; } = [];
    }
}
