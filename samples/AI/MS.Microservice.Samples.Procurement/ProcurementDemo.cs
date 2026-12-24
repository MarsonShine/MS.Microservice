using System.Text.Json;
using MS.Microservice.AI.AgentHarness;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Procurement.Domain;

namespace MS.Microservice.Samples.Procurement;

/// <summary>业务数据和内核快照分别提交，可用两个进程复现订单已生效却未收到回执的场景。</summary>
public sealed class ProcurementDemo : IAgentAuthorization, IWriteRecoveryAccess
{
    public const string DomainName = "procurement";
    public const string RequestId = "keyboards";
    public static readonly AgentIdentity Inspector = new("tenant", "accountant", "settlement");
    public static readonly AgentIdentity Manager = new("tenant", "manager", "approval-desk");
    private static readonly AgentIdentity Buyer = new("tenant", "operator", "bot");
    private readonly SimulatedSupplier supplier;

    public AgentWorkflowHost Workflow
    {
        get;
    }

    public ProcurementDemo(IRunStore store, SimulatedSupplier supplier, Fault fault = Fault.None,
        Action? afterSubmit = null, IModelGateway? model = null)
    {
        this.supplier = supplier;
        var quote = new QueryTool(new ToolContract("quote", "1", "查指定供应商库存和含税报价", KnownSupplier,
            value => Quote.FromJson(value) is { Quantity: > 0, Available: >= 0, Version: > 0 })
        {
            ModelValue = value => JsonSerializer.Serialize(QuoteFields(Quote.FromJson(value)!)),
            ModelArgument = supplier => supplier
        },
            new QuoteTool(supplier), TimeSpan.FromSeconds(5));
        var policy = new WritePolicy(TimeSpan.FromDays(1), TimeSpan.FromDays(2), TimeSpan.FromSeconds(10));
        var save = new SafeWriteTool(
            new ToolContract("save-draft", "2", "按已核实的报价保存草稿", KnownSupplier,
                value => Draft.FromJson(value) is { Number.Length: > 0 })
            {
                ModelValue = DraftSummary
            },
            new PurchaseWriter(supplier, submitting: false, fault, null), policy);
        var submit = new ApprovalTool(
            new ToolContract("submit-order", "2", "申请批准并提交与草稿一致的订单", KnownSupplier,
                value => Order.FromJson(value) is { Number.Length: > 0 })
            {
                ModelValue = OrderSummary
            },
            new PurchaseWriter(supplier, submitting: true, fault, afterSubmit), policy,
            new OrderApproval(supplier, Manager), TimeSpan.FromHours(1));
        var limits = new AgentLimits(40, 18, 20, 16, TimeSpan.FromHours(4));
        var definition = new AgentDefinition(DomainName, "v1.2", limits, this, new PurchaseRules(),
            [quote, save, submit], model is null ? new PurchaseScript() : null, model);
        Workflow = new AgentWorkflowHost(definition, Buyer, store);
    }

    private static object QuoteFields(Quote quote) => new
    {
        quote.Supplier,
        quote.Product,
        quote.Quantity,
        quote.Available,
        quote.TaxIncludedTotal,
        quote.Version
    };

    private static string DraftSummary(string value)
    {
        var draft = Draft.FromJson(value)!;
        return JsonSerializer.Serialize(new
        {
            draft.Number,
            draft.QuoteStep,
            Quote = QuoteFields(draft.Quote)
        });
    }

    private static string OrderSummary(string value)
    {
        var order = Order.FromJson(value)!;
        var quote = order.Draft.Quote;
        return JsonSerializer.Serialize(new
        {
            order.Number,
            Draft = order.Draft.Number,
            quote.Supplier,
            quote.Quantity,
            quote.TaxIncludedTotal,
            quote.Version
        });
    }

    public bool CanRun(AgentIdentity actor, string domain) => actor == Buyer && domain == DomainName && supplier.CanRun;

    // 复核报价和提交订单是两个独立步骤。即使宿主一直在运行，提交前也要检查采购人是否仍有权限。
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) =>
        CanRun(actor, domain) && (argument is null || KnownSupplier(argument)) &&
        (tool is "quote" or "save-draft" || (tool == "submit-order" && supplier.CanSubmit));

    /// <summary>记录宿主已确认退出的那次执行。未提供记录，或记录与当前票据不符时，财务人员不能接手。</summary>
    public WriteRecoveryTicket? StoppedExecution
    {
        get; init;
    }

    public bool CanRecover(AgentIdentity inspector, WriteRequest request) =>
        inspector == Inspector && CanReconcile(inspector, request);

    public bool HasStopped(WriteRecoveryTicket ticket) => ticket == StoppedExecution;

    /// <summary>判断能否查询本次采购的草稿或订单结果。</summary>
    /// <remarks>仅允许财务核对人和仍有下单权限的采购人查询。</remarks>
    public bool CanReconcile(AgentIdentity inspector, WriteRequest request) =>
        (inspector == Inspector || inspector == Buyer && supplier.CanSubmit) &&
        request.Scope == new RunKey(DomainName, Buyer, RequestId) &&
        request.Tool is "save-draft" or "submit-order" && KnownSupplier(request.Argument);

    private static bool KnownSupplier(string supplier) => supplier is "A" or "B";

    public async Task<RunSnapshot> StartAsync(CancellationToken token = default)
    {
        var start = await Workflow.StartAsync(RequestId, PurchaseRules.Goal, "input-1", token);
        return await Workflow.RunAsync(RequestId, start.Version, token);
    }

    public async Task<ApprovalResult> DecideAsync(Guid approvalId, ApprovalChoice choice, CancellationToken token = default)
    {
        var preview = await Workflow.GetApprovalAsync(RequestId, Manager, token);
        if (preview.ApprovalId != approvalId)
        {
            throw new ArgumentException("这份申请已经失效，请查看当前审批预览。", nameof(approvalId));
        }

        return await Workflow.DecideAsync(RequestId, Manager, preview, choice, token);
    }

    public async Task<RunSnapshot> ContinueAsync(CancellationToken token = default)
    {
        var current = await Workflow.GetAsync(RequestId, token);
        return await Workflow.RunAsync(RequestId, current.Version, token);
    }

    /// <summary>以财务人员的身份查询原操作是否生效，只返回处理进度。</summary>
    /// <remarks>采购人账号已停用时仍可查询，财务人员不会因此取得下单权限。</remarks>
    public async Task<ReconciliationTicket> InspectOrderAsync(CancellationToken token = default)
    {
        var ticket = await Workflow.GetReconciliationAsync(RequestId, Inspector, token);
        return await Workflow.ReconcileAsAsync(RequestId, Inspector, ticket, token);
    }

    /// <summary>查询草稿或订单是否已保存，返回最新的采购进度。</summary>
    /// <remarks>结果尚未确认时不会再次提交。确认写入成功后，只有采购人仍有下单权限，任务才会继续。</remarks>
    public async Task<RunSnapshot> ReconcileAsync(CancellationToken token = default)
    {
        var current = await Workflow.GetAsync(RequestId, token);
        if (current.Status is not (RunStatus.NeedsReconciliation or RunStatus.WaitingExternal))
        {
            return current;
        }

        var verified = await InspectOrderAsync(token);
        return verified.Status == RunStatus.Running && supplier.CanSubmit
            ? await Workflow.RunAsync(RequestId, verified.Version, token)
            : await Workflow.GetAsync(RequestId, token);
    }
}
