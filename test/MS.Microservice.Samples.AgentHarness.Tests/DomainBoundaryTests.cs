using System.Reflection;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Contracts;
using MS.Microservice.Samples.Contracts.Domain;
using MS.Microservice.Samples.Procurement;
using MS.Microservice.Samples.Procurement.Domain;
using MS.Microservice.Samples.Warranty;
using MS.Microservice.Samples.Warranty.Domain;
using Xunit;

namespace MS.Microservice.Samples.AgentHarness.Tests;

public sealed class DomainBoundaryTests
{
    [Fact]
    public async Task WarrantyUsesTheSharedReadOnlyContract()
    {
        using var env = new DemoWorkspace();
        var contract = new ReadOnlyContract(new ReadTool("purchase", WarrantyRules.Device));
        var demo = new WarrantyDemo(env.Store(), WarrantyCase.Valid, contract);
        var start = await demo.Workflow.StartAsync("case", WarrantyRules.Goal, "Valid");
        await contract.VerifyAsync(demo.Workflow, "case", start, "K1");
        Assert.Single(demo.Calls);
    }

    [Fact]
    public async Task ProcurementUsesTheSharedReadOnlyContractWithoutSavingADraft()
    {
        using var env = new DemoWorkspace();
        var contract = new ReadOnlyContract(new ReadTool("quote", "B"));
        var demo = env.Open(model: contract);
        var start = await demo.Workflow.StartAsync(ProcurementDemo.RequestId, PurchaseRules.Goal, "input-1");
        await contract.VerifyAsync(demo.Workflow, ProcurementDemo.RequestId, start, PurchaseRules.Product);
        var business = env.Supplier().Inspect();
        Assert.Equal(0, business.DraftCalls);
        Assert.Equal(0, business.SubmitCalls);
    }

    [Fact]
    public async Task ContractReviewUsesTheSharedReadOnlyContract()
    {
        using var env = new DemoWorkspace();
        var contract = new ReadOnlyContract(ClauseQuery.Read("main"));
        var demo = new ContractDemo(env.Store(), "review", ContractLibrary.Second, contract);
        await contract.VerifyAsync(demo.Workflow, "review", await demo.StartAsync(), "C-7");
        Assert.Equal("main", Assert.Single(demo.Calls));
    }

    [Fact]
    public async Task SameActorStoreAndRequestIdStillHaveSeparateHistories()
    {
        using var env = new DemoWorkspace();
        var purchase = env.Open();
        var warranty = new WarrantyDemo(env.Store(), WarrantyCase.Valid);
        const string key = ProcurementDemo.RequestId;
        var contracts = new ContractDemo(env.Store(), key, ContractLibrary.Second);
        var first = await warranty.RunAsync(key);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => contracts.Workflow.GetAsync(key));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => purchase.Workflow.ReplayAsync(key));
        var second = await purchase.StartAsync();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => contracts.Workflow.ReplayAsync(key));
        var third = await contracts.RunAsync();
        Assert.NotEqual(first.Snapshot.RunId, second.RunId);
        Assert.NotEqual(first.Snapshot.RunId, third.Snapshot.RunId);
        Assert.NotEqual(second.RunId, third.Snapshot.RunId);
        Assert.Equal(AgentStopReason.Accepted, third.Snapshot.Reason);
        Assert.Empty(third.Snapshot.Actions);
        Assert.All(third.Events, entry => Assert.Equal(third.Snapshot.RunId, entry.RunId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            contracts.Workflow.GetApprovalAsync(key, ProcurementDemo.Manager));
        var current = await warranty.Workflow.ReplayAsync(key);
        Assert.Equal(first.Snapshot.RunId, current.Snapshot.RunId);
        Assert.Empty(current.Snapshot.Actions);
        Assert.Equal(RunStatus.WaitingApproval, second.Status);
        Assert.All(current.Events, e => Assert.Equal(first.Snapshot.RunId, e.RunId));
        Assert.All((await purchase.Workflow.ReplayAsync(key)).Events, e => Assert.Equal(second.RunId, e.RunId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            warranty.Workflow.GetApprovalAsync(key, ProcurementDemo.Manager));
    }

    [Fact]
    public async Task PurchaseGatewayCannotCallCustomerTools()
    {
        using var env = new DemoWorkspace();
        var wrong = new ScriptGateway(new WarrantyScript(new DateOnly(2026, 6, 15)));
        var result = await env.Open(model: wrong).StartAsync();
        Assert.Equal(AgentStopReason.InvalidProposal, result.Reason);
        Assert.Equal(0, result.Usage.ToolCalls);
        Assert.Empty(result.Actions);
        Assert.Equal(0, env.Supplier().Inspect().SubmitCalls);
    }

    [Theory]
    [InlineData("warranty", "quote")]
    [InlineData("warranty", "clause")]
    [InlineData("procurement", "clause")]
    [InlineData("contracts", "purchase")]
    [InlineData("contracts", "quote")]
    public async Task AValidQueryFromAnotherDomainIsNeverDispatched(string domain, string tool)
    {
        using var env = new DemoWorkspace();
        var query = tool switch
        {
            "clause" => ClauseQuery.Read("main"),
            "purchase" => new ReadTool("purchase", WarrantyRules.Device),
            "quote" => new ReadTool("quote", "B"),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
        var wrong = new ReadOnlyContract(query);
        var result = domain switch
        {
            "warranty" => (await new WarrantyDemo(env.Store(), WarrantyCase.Valid, wrong).RunAsync("case")).Snapshot,
            "procurement" => await env.Open(model: wrong).StartAsync(),
            "contracts" => (await new ContractDemo(env.Store(), "case", ContractLibrary.Second, wrong).RunAsync()).Snapshot,
            _ => throw new ArgumentOutOfRangeException(nameof(domain))
        };
        Assert.Equal(AgentStopReason.InvalidProposal, result.Reason);
        Assert.Equal(0, result.Usage.ToolCalls);
        Assert.Empty(result.Actions);
        Assert.Equal(0, env.Supplier().Inspect().SubmitCalls);
    }

    [Fact]
    public async Task BothDemosSupportReplacingTheDecisionSourceWithAGateway()
    {
        using var env = new DemoWorkspace();
        var warranty = new ScriptGateway(new WarrantyScript(new DateOnly(2026, 6, 15)));
        var customer = new WarrantyDemo(env.Store(), WarrantyCase.Supplement, warranty);
        var reply = (await customer.RunAsync("test")).Snapshot;
        Assert.Equal(WarrantyRules.Covered, reply.Answer?.Answer);
        Assert.Equal(4, warranty.Calls);
        Assert.Equal(warranty.Calls, reply.Usage.Requests);

        var buyer = new ScriptGateway(new PurchaseScript());
        var purchase = env.Open(model: buyer);
        var pending = await purchase.StartAsync();
        Assert.Equal(RunStatus.WaitingApproval, pending.Status);
        var last = pending.Actions[^1].Approval!;
        await purchase.DecideAsync(last.ApprovalId, ApprovalChoice.Approve);
        var completed = await purchase.ContinueAsync();
        Assert.Equal(PurchaseRules.Answer, completed.Answer?.Answer);
        Assert.Equal(buyer.Calls, completed.Usage.Requests);
        Assert.Equal(1, env.Supplier().Inspect().OrderCount);
        var receipt = buyer.Inputs[^1].Context.Writes[^1];
        Assert.Equal(Guid.Empty, receipt.OperationId);
        Assert.Null(receipt.ApprovalId);
        Assert.DoesNotContain("OperationId", receipt.Value);
        Assert.DoesNotContain(completed.Actions[^1].Request.OperationId.ToString(), receipt.Value);
        var proof = warranty.Inputs[^1].Context.Observations.Single(o => o.Request.ToolName == "supplement");
        Assert.DoesNotContain("Tenant", proof.Value);
        Assert.DoesNotContain("Buyer", proof.Value);
    }

    [Fact]
    public void DomainAssembliesOnlyUseTheSharedContracts()
    {
        Assembly[] domains = [typeof(WarrantyRules).Assembly, typeof(PurchaseRules).Assembly, typeof(ContractRules).Assembly];
        foreach (var domain in domains)
        {
            var dependency = Assert.Single(SharedDependencies(domain));
            Assert.Equal(typeof(AgentContext).Assembly.GetName().Name, dependency);
        }

        Assembly[] hosts = [typeof(WarrantyDemo).Assembly, typeof(ProcurementDemo).Assembly, typeof(ContractDemo).Assembly];
        foreach (var host in hosts)
        {
            var samples = SharedDependencies(host)
                .Where(name => name.StartsWith("MS.Microservice.Samples.", StringComparison.Ordinal));
            string[] allowed = [host.GetName().Name + ".Domain", "MS.Microservice.Samples.AgentHarness.Hosting"];
            Assert.All(samples, name => Assert.Contains(name, allowed));
        }
    }

    private static IEnumerable<string> SharedDependencies(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(entry => entry.Name!)
            .Where(name => name.StartsWith("MS.Microservice.", StringComparison.Ordinal));
}
