using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Procurement;
using MS.Microservice.Samples.Procurement.Domain;
using Xunit;
using static MS.Microservice.Samples.Procurement.ProcurementDemo;

namespace MS.Microservice.Samples.AgentHarness.Tests;

public sealed class ProcurementTests : IDisposable
{
    private readonly DemoWorkspace env = new();

    private async Task<ApprovalPreview> ApprovedAsync()
    {
        var waiting = await env.Open().StartAsync();
        Assert.Equal(RunStatus.WaitingApproval, waiting.Status);
        var preview = await env.Open().Kernel.GetApprovalAsync(RequestId, Manager);
        await env.Open().DecideAsync(preview.ApprovalId, ApprovalChoice.Approve);
        return preview;
    }

    [Fact]
    public async Task FiveKeyboardsRequireEvidenceFromTheSelectedSupplier()
    {
        var preview = await ApprovedAsync();
        Assert.Contains("供应商 B", preview.Request.Plan.Preview);
        Assert.Contains("5 把 KB-87", preview.Request.Plan.Preview);
        Assert.Contains("480", preview.Request.Plan.Preview);
        Assert.Equal("v1", preview.Request.Plan.TargetVersion);
        var before = env.Supplier().Inspect();
        Assert.Equal(1, before.DraftCount);
        Assert.Equal(0, before.SubmitCalls);
        Assert.Equal(0, before.OrderCount);

        var done = await env.Open().ContinueAsync();
        Assert.Equal(PurchaseRules.Answer, done.Answer?.Answer);
        Assert.Equal(["A", "B"], done.Steps.OfType<ToolObservation>().Select(o => o.Request.Query));
        Assert.Equal(3, done.Answer!.EvidenceSteps.Length);
        Assert.Equal(5, done.Usage.ToolCalls);
        Assert.Equal(preview.ApprovalId, done.Steps.OfType<WriteObservation>().Last().ApprovalId);
        Assert.Equal(1, env.Supplier().Inspect().SubmitCalls);
        Assert.Equal(480m, env.Supplier().Inspect().OrderedTotal);
        Assert.Equal(0, done.Usage.Requests);

        // 供应商暂时不可读时，回放仍只取内核已经保存的事实。
        using var offline = new FileStream(Path.Combine(env.Business, "supplier.json"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var replay = await env.Open().Kernel.ReplayAsync(RequestId);
        Assert.Equal(done.Version, replay.Snapshot.Version);
        Assert.Equal(PurchaseRules.Answer, replay.Snapshot.Answer?.Answer);
    }

    [Fact]
    public async Task LostDraftReceiptIsCheckedBeforeApprovalAndNeverResent()
    {
        var waiting = await env.Open(Fault.LoseDraftReceipt).StartAsync();
        Assert.Equal(RunStatus.NeedsReconciliation, waiting.Status);
        var original = Assert.Single(waiting.Actions);
        var result = await env.Open().ReconcileAsync();
        Assert.Equal(RunStatus.WaitingApproval, result.Status);
        Assert.Equal(original.Request, result.Actions[0].Request);
        Assert.Equal(1, result.Actions[0].Lookups);
        var business = env.Supplier().Inspect();
        Assert.Equal(1, business.DraftCalls);
        Assert.Equal(1, business.DraftCount);
        Assert.Equal(0, business.OrderCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangeBelowCeilingRequiresNewDraftAndApproval(bool afterCheck)
    {
        var old = await ApprovedAsync();
        if (afterCheck)
        {
            var host = env.Open().Kernel;
            await host.StepAsync(RequestId, (await host.GetAsync(RequestId)).Version);
        }

        env.Supplier().Reprice(490);
        var waiting = await env.Open().ContinueAsync();
        Assert.Equal(RunStatus.WaitingApproval, waiting.Status);
        var fresh = await env.Open().Kernel.GetApprovalAsync(RequestId, Manager);
        Assert.NotEqual(old.ApprovalId, fresh.ApprovalId);
        Assert.NotEqual(old.Request.OperationId, fresh.Request.OperationId);
        Assert.Contains("490", fresh.Request.Plan.Preview);
        Assert.Equal("v2", fresh.Request.Plan.TargetVersion);
        Assert.Equal(1, env.Supplier().Inspect().DraftCount);
        Assert.Equal(2, env.Supplier().Inspect().DraftCalls);
        Assert.Equal(0, env.Supplier().Inspect().OrderCount);
        Assert.Equal(afterCheck ? 1 : 0, env.Supplier().Inspect().SubmitCalls);
        await Assert.ThrowsAsync<ArgumentException>(() => env.Open().DecideAsync(old.ApprovalId, ApprovalChoice.Approve));
        await env.Open().DecideAsync(fresh.ApprovalId, ApprovalChoice.Approve);
        var end = await env.Open().ContinueAsync();
        Assert.Equal(RunStatus.Succeeded, end.Status);
        Assert.Equal(490m, env.Supplier().Inspect().OrderedTotal);
        Assert.Equal(1, env.Supplier().Inspect().OrderCount);
    }

    [Theory]
    [InlineData(true, AgentStopReason.AccessDenied)]
    [InlineData(false, AgentStopReason.TargetBlocked)]
    public async Task RevocationOrExcessPricePreventsEvenCallingSubmit(bool revoke, AgentStopReason reason)
    {
        await ApprovedAsync();
        if (revoke)
        {
            env.Supplier().Revoke();
        }
        else
        {
            env.Supplier().Reprice(510);
        }

        var blocked = await env.Open().ContinueAsync();
        Assert.Equal(reason, blocked.Reason);
        Assert.Equal(0, env.Supplier().Inspect().SubmitCalls);
        Assert.Equal(0, env.Supplier().Inspect().OrderCount);
    }

    [Fact]
    public async Task RevocationAfterTargetCheckStopsTheSameHostBeforeSubmit()
    {
        await ApprovedAsync();
        var host = env.Open();
        var approved = await host.Kernel.GetAsync(RequestId);
        var checkedTarget = await host.Kernel.StepAsync(RequestId, approved.Version);
        Assert.Equal(WriteStatus.Ready, checkedTarget.Actions.Last().Status);

        env.Supplier().Revoke();
        var blocked = await host.ContinueAsync();

        Assert.Equal(AgentStopReason.AccessDenied, blocked.Reason);
        Assert.Equal(checkedTarget.Usage.ToolCalls, blocked.Usage.ToolCalls);
        var business = env.Supplier().Inspect();
        Assert.Equal(0, business.SubmitCalls);
        Assert.Equal(0, business.OrderCount);
    }

    [Fact]
    public async Task OnlyMatchingOrderAndApprovalEstablishCompletion()
    {
        var approval = await ApprovedAsync();
        var pending = await env.Open(Fault.LoseOrderReceipt).ContinueAsync();
        Assert.Equal(RunStatus.NeedsReconciliation, pending.Status);
        Assert.Null(pending.Answer);
        var unavailable = await env.Open(Fault.LookupUnavailable).ReconcileAsync();
        Assert.Equal(RunStatus.NeedsReconciliation, unavailable.Status);
        Assert.Equal(1, env.Supplier().Inspect().SubmitCalls);
        var result = await env.Open().ReconcileAsync();
        var writes = result.Steps.OfType<WriteObservation>().ToList();
        var order = writes[^1];
        Assert.Equal(approval.ApprovalId, order.ApprovalId);
        Assert.Equal(1, env.Supplier().Inspect().OrderCount);
        Assert.Equal(1, env.Supplier().Inspect().SubmitCalls);

        var rules = new PurchaseRules();
        var context = new AgentContext(PurchaseRules.Goal, [], [.. result.Steps.OfType<ToolObservation>()], null)
        {
            Writes = [writes[0]]
        };
        Assert.Equal(GoalVerdict.Revise, rules.Verify(context, result.Answer!).Verdict);
        var unsigned = context with
        {
            Writes = [writes[0], order with { ApprovalId = null }]
        };
        Assert.Equal(GoalVerdict.Revise, rules.Verify(unsigned, result.Answer!).Verdict);
        var forged = context with
        {
            Writes = [writes[0], order with { OperationId = Guid.NewGuid() }]
        };
        Assert.Equal(GoalVerdict.Rejected, rules.Verify(forged, result.Answer!).Verdict);
    }

    public void Dispose() => env.Dispose();
}
