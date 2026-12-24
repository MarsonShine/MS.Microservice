using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

internal sealed record ApprovalWait(Guid ApprovalId, string RequestId, string CheckpointId, JsonElement Payload);

// 只保留本轮最后一个检查点，随业务快照一起提交。运行中间产生的检查点不能单独用于恢复。
internal sealed class WorkflowCheckpoint : ICheckpointStore<JsonElement>
{
    internal CheckpointInfo? Last
    {
        get; private set;
    }
    internal JsonElement Payload
    {
        get; private set;
    }

    internal WorkflowCheckpoint(CheckpointInfo? last = null, JsonElement payload = default)
    {
        Last = last;
        Payload = payload;
    }

    public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement data, CheckpointInfo? parent)
    {
        Payload = data.Clone();
        Last = new CheckpointInfo(sessionId, Guid.NewGuid().ToString("N"));
        return ValueTask.FromResult(Last);
    }

    public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo checkpoint) =>
        Last == checkpoint && checkpoint.SessionId == sessionId
            ? ValueTask.FromResult(Payload)
            : throw new InvalidDataException("检查点与当前会话不匹配。");

    public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? parent) =>
        ValueTask.FromResult<IEnumerable<CheckpointInfo>>(Last?.SessionId == sessionId && parent is null ? [Last] : []);
}

internal static class ApprovalWorkflow
{
    private static readonly Workflow Graph = Build();

    private static Workflow Build()
    {
        var port = RequestPort.Create<string, ApprovalChoice>("approval");
        Func<string, string> request = binding => binding;
        Func<ApprovalChoice, bool> approve = _ => true;
        Func<ApprovalChoice, bool> decline = _ => false;
        var start = request.BindAsExecutor("request", threadsafe: true);
        var granted = approve.BindAsExecutor("approve", threadsafe: true);
        var denied = decline.BindAsExecutor("decline", threadsafe: true);
        return new WorkflowBuilder(start)
            .AddEdge(start, port)
            .AddSwitch(port, branches => branches
                .AddCase<ApprovalChoice>(choice => choice == ApprovalChoice.Approve, [granted])
                .WithDefault([denied]))
            .WithOutputFrom(granted, denied)
            .Build();
    }

    private static string Binding(ApprovalRecord approval) => $"{approval.ApprovalId:N}/{approval.RequestDigest}";

    internal static async Task<ApprovalWait> StartAsync(ApprovalRecord approval, CancellationToken token)
    {
        var store = new WorkflowCheckpoint();
        var environment = InProcessExecution.Concurrent.WithCheckpointing(CheckpointManager.CreateJson(store));
        await using var run = await environment.RunAsync(Graph, Binding(approval), approval.ApprovalId.ToString("N"),
            cancellationToken: token).ConfigureAwait(false);
        var request = run.OutgoingEvents.OfType<RequestInfoEvent>().Single().Request;
        return new ApprovalWait(approval.ApprovalId, request.RequestId, store.Last!.CheckpointId, store.Payload);
    }

    internal static async Task<ApprovalChoice> DecideAsync(ApprovalWait wait, ApprovalRecord approval,
        ApprovalChoice choice, CancellationToken token)
    {
        var checkpoint = new CheckpointInfo(approval.ApprovalId.ToString("N"), wait.CheckpointId);
        var store = new WorkflowCheckpoint(checkpoint, wait.Payload);
        var environment = InProcessExecution.Concurrent.WithCheckpointing(CheckpointManager.CreateJson(store));
        await using var run = await environment.ResumeAsync(Graph, checkpoint, cancellationToken: token).ConfigureAwait(false);
        var request = run.OutgoingEvents.OfType<RequestInfoEvent>().Single().Request;
        if (request.RequestId != wait.RequestId || !request.TryGetDataAs<string>(out var binding) || binding != Binding(approval))
        {
            throw new InvalidDataException("待回复的请求与审批申请不匹配。");
        }

        if (!await run.ResumeAsync([request.CreateResponse(choice)], cancellationToken: token).ConfigureAwait(false) ||
            run.OutgoingEvents.OfType<WorkflowOutputEvent>().Single().Data is not bool granted ||
            granted != (choice == ApprovalChoice.Approve))
        {
            throw new InvalidDataException("无法确认审批回复。");
        }

        return granted ? ApprovalChoice.Approve : ApprovalChoice.Decline;
    }
}
