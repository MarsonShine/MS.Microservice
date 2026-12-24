using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.Samples.AgentHarness.Hosting;
using MS.Microservice.Samples.Procurement;
using MS.Microservice.Samples.Procurement.Domain;
using static MS.Microservice.Samples.Procurement.ProcurementDemo;

var live = args.LastOrDefault() == "--live";
var options = live ? args[..^1] : args;
if (options.Length < 2 || options.Length != (options[0] is "approve" or "decline" ? 3 : 2))
{
    Console.Error.WriteLine("用法：Procurement <命令> <示例目录> [审批编号] [--live]");
    return 2;
}

var command = options[0];
var folder = Path.Combine(options[1], "procurement");
var store = new LocalRunStore(Path.Combine(folder, "runs"));
var supplier = new SimulatedSupplier(Path.Combine(folder, "business"));
var fault = command switch
{
    "start-lost" => Fault.LoseDraftReceipt,
    "run-lost" => Fault.LoseOrderReceipt,
    "offline" => Fault.LookupUnavailable,
    _ => Fault.None
};

try
{
    using var model = new DemoModel(live, "Procurement", PurchaseRules.Instructions);
    // 只有显式故障命令才会退出进程。此时模拟订单已经独立落盘，内核尚未保存回执。
    Action? crash = command == "run-crash" ? () => Environment.Exit(86) : null;
    var demo = new ProcurementDemo(store, supplier, fault, crash, model.Gateway);
    switch (command)
    {
        case "start":
        case "start-lost":
            await demo.StartAsync();
            break;
        case "approve":
        case "decline":
            await demo.DecideAsync(Guid.Parse(options[2]),
                command == "approve" ? ApprovalChoice.Approve : ApprovalChoice.Decline);
            break;
        case "quote490":
        case "quote510":
            supplier.Reprice(command == "quote490" ? 490 : 510);
            break;
        case "inspect":
            var result = await demo.InspectOrderAsync();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                result.Version,
                Status = result.Status.ToString()
            }));
            return 0;
        case "disable":
            supplier.DisableBuyer();
            return 0;
        case "revoke":
            supplier.Revoke();
            break;
        case "run":
        case "run-lost":
        case "run-crash":
            await demo.ContinueAsync();
            break;
        case "recover":
            var current = await demo.Workflow.GetAsync(RequestId);
            if (current.ExecutionId is { } execution)
            {
                await demo.Workflow.RecoverAsync(RequestId, current.Version, execution);
            }
            break;
        case "offline":
        case "reconcile":
            await demo.ReconcileAsync();
            break;
        case "replay":
        case "status":
            break;
        default:
            Console.Error.WriteLine("未知命令，请查看示例运行指南。");
            return 2;
    }

    var replay = await demo.Workflow.ReplayAsync(RequestId);
    var approval = replay.Snapshot.Status == RunStatus.WaitingApproval && command != "replay"
        ? await demo.Workflow.GetApprovalAsync(RequestId, Manager) : null;
    object? business = null;
    if (command != "replay")
    {
        var summary = supplier.Inspect();
        business = supplier.CanSubmit ? summary : new
        {
            summary.SubmitCalls,
            summary.OrderCount,
            summary.CanSubmit
        };
    }

    Console.WriteLine(Diagnostics.Describe(replay, business, approval, [PurchaseScript.NoOffer]));
    return 0;
}
catch (Exception error) when (error is ArgumentException or FormatException or KeyNotFoundException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("请核对示例目录、运行状态和审批编号。");
    return 2;
}
