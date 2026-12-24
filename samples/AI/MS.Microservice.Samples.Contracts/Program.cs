using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.Samples.AgentHarness.Hosting;
using MS.Microservice.Samples.Contracts;
using MS.Microservice.Samples.Contracts.Domain;

if (args is not [var scenario, var directory] ||
    scenario is not ("v1" or "v2" or "reverse" or "revise" or "conflict" or "missing"))
{
    Console.Error.WriteLine("用法：Contracts <v1|v2|reverse|revise|conflict|missing> <示例目录>");
    return 2;
}

var file = scenario switch
{
    "v1" => ContractLibrary.First,
    "missing" => ContractLibrary.Second with { Addendum = null },
    "conflict" => ContractLibrary.Second with { Confirmation = new PaymentClause("v2", "R-1", 15, true) },
    _ => ContractLibrary.Second
};
var store = new LocalRunStore(Path.Combine(directory, "contracts"));
var model = new ContractModel(addendumFirst: scenario == "reverse", revise: scenario == "revise");
var demo = new ContractDemo(store, Guid.NewGuid().ToString("N"), file, model);
var replay = await demo.RunAsync();
var business = new { file.Version, Queries = demo.Calls };
Console.WriteLine(Diagnostics.Describe(replay, business, null,
    [ContractRules.Missing, ContractRules.Conflict, ContractRules.Unverified]));
return 0;
