using System.Reflection;
using MS.Microservice.AI.AgentHarness.Abstractions;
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
        var start = await demo.Kernel.StartAsync("case", WarrantyRules.Goal, "Valid");
        await contract.VerifyAsync(demo.Kernel, "case", start, "K1");
        Assert.Single(demo.Calls);
    }

    [Fact]
    public async Task ProcurementUsesTheSharedReadOnlyContractWithoutSavingADraft()
    {
        using var env = new DemoWorkspace();
        var contract = new ReadOnlyContract(new ReadTool("quote", "B"));
        var demo = env.Open(model: contract);
        var start = await demo.Kernel.StartAsync(ProcurementDemo.RequestId, PurchaseRules.Goal, "input-1");
        await contract.VerifyAsync(demo.Kernel, ProcurementDemo.RequestId, start, PurchaseRules.Product);
        var business = env.Supplier().Inspect();
        Assert.Equal(0, business.DraftCalls);
        Assert.Equal(0, business.SubmitCalls);
    }

    [Fact]
    public async Task SameActorStoreAndRequestIdStillHaveSeparateHistories()
    {
        using var env = new DemoWorkspace();
        var purchase = env.Open();
        var warranty = new WarrantyDemo(env.Store(), WarrantyCase.Valid);
        const string key = ProcurementDemo.RequestId;
        var first = await warranty.RunAsync(key);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => purchase.Kernel.ReplayAsync(key));
        var second = await purchase.StartAsync();
        Assert.NotEqual(first.Snapshot.RunId, second.RunId);
        var current = await warranty.Kernel.ReplayAsync(key);
        Assert.Equal(first.Snapshot.RunId, current.Snapshot.RunId);
        Assert.Empty(current.Snapshot.Actions);
        Assert.Equal(RunStatus.WaitingApproval, second.Status);
        Assert.All(current.Events, e => Assert.Equal(first.Snapshot.RunId, e.RunId));
        Assert.All((await purchase.Kernel.ReplayAsync(key)).Events, e => Assert.Equal(second.RunId, e.RunId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            warranty.Kernel.GetApprovalAsync(key, ProcurementDemo.Manager));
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
        foreach (var domain in new[] { typeof(WarrantyRules).Assembly, typeof(PurchaseRules).Assembly })
        {
            var dependency = Assert.Single(SharedDependencies(domain));
            Assert.Equal(typeof(AgentContext).Assembly.GetName().Name, dependency);
        }

        Assert.DoesNotContain(SharedDependencies(typeof(WarrantyDemo).Assembly), n => n.Contains("Procurement"));
        Assert.DoesNotContain(SharedDependencies(typeof(ProcurementDemo).Assembly), n => n.Contains("Warranty"));
    }

    private static IEnumerable<string> SharedDependencies(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(entry => entry.Name!)
            .Where(name => name.StartsWith("MS.Microservice.", StringComparison.Ordinal));
}
