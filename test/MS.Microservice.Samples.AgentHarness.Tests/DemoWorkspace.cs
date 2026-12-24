using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.AI.AgentHarness.Adapters;
using MS.Microservice.Samples.Procurement;

namespace MS.Microservice.Samples.AgentHarness.Tests;

internal sealed class DemoWorkspace : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "sample-runs", Guid.NewGuid().ToString("N")));

    internal string Business => Path.Combine(root.FullName, "business");
    internal LocalRunStore Store() => new(Path.Combine(root.FullName, "runs"));
    internal SimulatedSupplier Supplier() => new(Business);
    internal ProcurementDemo Open(Fault fault = Fault.None, IModelGateway? model = null) =>
        new(Store(), Supplier(), fault, model: model);

    public void Dispose() => root.Delete(recursive: true);
}

internal sealed class ScriptGateway(IDecisionSource script) : IModelGateway
{
    public string Route => "test/script";
    public decimal? MaxRequestCost => null;
    internal List<ModelInput> Inputs { get; } = [];
    internal int Calls => Inputs.Count;

    public async ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
    {
        Inputs.Add(input);
        return new ModelReply(await script.DecideAsync(input.Context, cancellationToken));
    }
}
