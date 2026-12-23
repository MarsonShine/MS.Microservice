using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.Samples.AgentHarness.Hosting;
using MS.Microservice.Samples.Warranty;
using MS.Microservice.Samples.Warranty.Domain;

if (args is not ([_, _] or [_, _, "--live"]) || !Enum.TryParse<WarrantyCase>(args[0], true, out var example) ||
    !Enum.IsDefined(example))
{
    Console.Error.WriteLine("用法：Warranty <valid|supplement|missing|expired|lapsed|mismatch|foreign|injected> <示例目录> [--live]");
    return 2;
}

using var model = new DemoModel(args.Length == 3, "Warranty", WarrantyRules.Instructions);
var store = new LocalRunStore(Path.Combine(args[1], "warranty"));
var demo = new WarrantyDemo(store, example, model.Gateway);
var replay = await demo.RunAsync(example + "-" + Guid.NewGuid().ToString("N"));
var business = new { Queries = demo.Calls };
Console.WriteLine(Diagnostics.Describe(replay, business, null,
    [WarrantyScript.MissingProof, WarrantyScript.MissingTerms, WarrantyRules.CheckOwnership]));
return 0;
