using System.Text.Json;
using MS.Microservice.AI.AgentHarness;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Procurement.Domain;

namespace MS.Microservice.Samples.Procurement;

/// <summary>业务数据和内核快照分别提交，可用两个进程复现订单已生效却未收到回执的场景。</summary>
public sealed class ProcurementDemo : IAgentAuthorization
{
    public const string DomainName = "procurement";
    public const string RequestId = "keyboards";
    public static readonly AgentIdentity Manager = new("tenant", "manager", "approval-desk");
    private static readonly AgentIdentity Buyer = new("tenant", "operator", "bot");
    private readonly SimulatedSupplier supplier;

    public AgentKernel Kernel
    {
        get;
    }

    public ProcurementDemo(IRunStore store, SimulatedSupplier supplier, Fault fault = Fault.None,
        Action? afterSubmit = null, IModelGateway? model = null)
    {
        this.supplier = supplier;
        var quote = new QueryTool(new ToolContract("quote", "1", "查指定供应商库存和含税报价", KnownSupplier,
            value => JsonSerializer.Deserialize<Quote>(value) is { Quantity: > 0, Available: >= 0, Version: > 0 }),
            new QuoteTool(supplier), TimeSpan.FromSeconds(5));
        var policy = new WritePolicy(TimeSpan.FromDays(1), TimeSpan.FromDays(2), TimeSpan.FromSeconds(10));
        var save = new SafeWriteTool(
            new ToolContract("save-draft", "1", "按已核实的报价保存草稿", KnownSupplier,
                value => JsonSerializer.Deserialize<Draft>(value) is { Number.Length: > 0 }),
            new PurchaseWriter(supplier, false, fault, null), policy);
        var submit = new ApprovalTool(
            new ToolContract("submit-order", "1", "申请批准并提交与草稿一致的订单", KnownSupplier,
                value => JsonSerializer.Deserialize<Order>(value) is { Number.Length: > 0 }),
            new PurchaseWriter(supplier, true, fault, afterSubmit), policy,
            new OrderApproval(supplier, Manager), TimeSpan.FromHours(1));
        var limits = new AgentLimits(40, 18, 20, 16, TimeSpan.FromHours(4));
        var definition = new AgentDefinition(DomainName, "v1", limits, this, new PurchaseRules(),
            [quote, save, submit], model is null ? new PurchaseScript() : null, model);
        Kernel = new AgentKernel(definition, Buyer, store);
    }

    public bool CanRun(AgentIdentity actor, string domain) => actor == Buyer && domain == DomainName;

    // 复核报价和提交订单是两个独立步骤。即使宿主一直在运行，提交前也要检查采购人是否仍有权限。
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) =>
        CanRun(actor, domain) && (argument is null || KnownSupplier(argument)) &&
        (tool is "quote" or "save-draft" || (tool == "submit-order" && supplier.CanSubmit));

    private static bool KnownSupplier(string supplier) => supplier is "A" or "B";

    public async Task<RunSnapshot> StartAsync(CancellationToken token = default)
    {
        var start = await Kernel.StartAsync(RequestId, PurchaseRules.Goal, "input-1", token);
        return await Kernel.RunAsync(RequestId, start.Version, token);
    }

    public async Task<ApprovalResult> DecideAsync(Guid approvalId, ApprovalChoice choice, CancellationToken token = default)
    {
        var preview = await Kernel.GetApprovalAsync(RequestId, Manager, token);
        if (preview.ApprovalId != approvalId)
        {
            throw new ArgumentException("这份申请已经失效，请查看当前审批预览。", nameof(approvalId));
        }

        return await Kernel.DecideAsync(RequestId, Manager, preview, choice, token);
    }

    public async Task<RunSnapshot> ContinueAsync(CancellationToken token = default)
    {
        var current = await Kernel.GetAsync(RequestId, token);
        return await Kernel.RunAsync(RequestId, current.Version, token);
    }

    public async Task<RunSnapshot> ReconcileAsync(CancellationToken token = default)
    {
        var current = await Kernel.GetAsync(RequestId, token);
        if (current.Status is not (RunStatus.NeedsReconciliation or RunStatus.WaitingExternal))
        {
            return current;
        }

        var action = current.Actions.LastOrDefault() ?? throw new UnauthorizedAccessException("请由有权查看原请求的人员核实。");
        var verified = await Kernel.ReconcileAsync(RequestId, current.Version, action.Request.OperationId, token);
        return verified.Status == RunStatus.Running
            ? await Kernel.RunAsync(RequestId, verified.Version, token) : verified;
    }
}
