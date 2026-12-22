using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness;

public sealed partial class AgentKernel
{
    /// <summary>只按原请求查证一次，不在本次调用中重发。查证次数、到期时间独立于正常任务预算。</summary>
    public async Task<RunSnapshot> ReconcileAsync(string requestId, long expectedVersion, Guid operationId,
        CancellationToken token = default)
    {
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (!CanReconcile(state, expectedVersion, operationId))
        {
            return Snapshot(state);
        }

        if (!CanSeeEvidence(state))
        {
            throw new UnauthorizedAccessException("当前身份无权核对这次写入。");
        }

        var action = state.Pending!;
        var tool = (MutationTool)definition.Tools[action.Request.Tool];
        var now = clock.GetUtcNow();
        if (now >= action.LookupUntil || action.Lookups >= tool.Policy.MaxLookups)
        {
            if (action.Status == WriteStatus.Pending)
            {
                var expired = state.Replace(action with
                {
                    Status = WriteStatus.Uncertain,
                    CheckAfter = null
                });
                state = await journal.TrySaveAsync(expired, RunEventKind.LookupRecorded, token).ConfigureAwait(false)
                    ?? await LoadAsync(requestId, token).ConfigureAwait(false);
            }

            return Snapshot(state);
        }

        if (action.CheckAfter > now)
        {
            return Snapshot(state);
        }

        var reserved = state.Replace(action with
        {
            Lookups = action.Lookups + 1
        }) with
        {
            Owner = new Execution(Guid.NewGuid(), now, action.Request.Tool)
        };
        var result = await IssueAsync(reserved, lookup: true, token).ConfigureAwait(false);
        return Snapshot(result ?? await LoadAsync(requestId, token).ConfigureAwait(false));
    }

    /// <summary>宿主核实处理人身份与外部凭据后提交结论。只接受已生效或确定未生效，不能借此批准新的写入。</summary>
    public async Task<RunSnapshot> ResolveAsync(string requestId, long expectedVersion, AgentIdentity reviewer,
        WriteReceipt receipt, string evidenceReference, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceReference);
        var state = await LoadAsync(requestId, token).ConfigureAwait(false);
        if (!CanReconcile(state, expectedVersion, receipt.OperationId))
        {
            return Snapshot(state);
        }

        var action = state.Pending!;
        if (reviewer.TenantId != actor.TenantId || definition.ResultReview?.CanReview(reviewer, action.Request) != true)
        {
            throw new UnauthorizedAccessException("当前处理人无权确认这笔业务的结果。");
        }

        if (receipt.Outcome is not (WriteOutcome.Confirmed or WriteOutcome.NotApplied) || !ValidReceipt(action, receipt))
        {
            throw new ArgumentException("核实结果必须与原请求和业务记录相符。", nameof(receipt));
        }

        var reviewed = action with
        {
            Review = new ManualReview(reviewer, evidenceReference, clock.GetUtcNow())
        };
        var next = RecordReceipt(state.Replace(reviewed), receipt, lookup: true);
        var saved = await journal.TrySaveAsync(next, RunEventKind.Reviewed, token).ConfigureAwait(false);
        return Snapshot(saved ?? await LoadAsync(requestId, token).ConfigureAwait(false));
    }

    private bool CanReconcile(RunState state, long version, Guid operationId) =>
        state.Version == version && profile.Matches(state.Profile) &&
        state.Status is RunStatus.NeedsReconciliation or RunStatus.WaitingExternal &&
        state.Pending?.Request.OperationId == operationId;

    private bool ValidReceipt(WriteAction action, WriteReceipt receipt)
    {
        var request = action.Request;
        var tool = (MutationTool)definition.Tools[request.Tool];
        if (receipt.OperationId != request.OperationId || receipt.RequestDigest != request.Digest())
        {
            return false;
        }

        if (receipt.Outcome != WriteOutcome.Confirmed)
        {
            return true;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(receipt.Value) && tool.Contract.AcceptsOutput(receipt.Value) &&
                tool.Handler.Matches(request, receipt.Value);
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or FormatException)
        {
            // 解析失败只说明回执不能作为证据，无法据此断定下游没有提交。
            return false;
        }
    }

    private RunState RecordReceipt(RunState state, WriteReceipt? receipt, bool lookup)
    {
        var action = state.Pending! with
        {
            CheckAfter = null
        };
        var request = action.Request;
        var loop = state.Loop;
        var outcome = receipt is not null && ValidReceipt(action, receipt) ? receipt.Outcome : WriteOutcome.Unknown;
        switch (outcome)
        {
            case WriteOutcome.TargetChanged when action.Approval is not null:
                return Supersede(state, action);

            case WriteOutcome.Confirmed:
                var fact = new WriteObservation(loop.Steps.Count + 1, request.OperationId, request.Tool,
                    request.ToolVersion, receipt!.Value!, action.Approval?.ApprovalId);
                return state.Replace(action with
                {
                    Status = WriteStatus.Confirmed
                }).Finish(loop.Append(fact));

            case WriteOutcome.Rejected:
                return state.Replace(action with
                {
                    Status = WriteStatus.Rejected
                })
                    .Finish(loop.Stop(AgentStopReason.WriteRejected));

            case WriteOutcome.NotApplied when lookup:
                if (action.Review is not null || action.Approval is not null ||
                    state.CancelRequested || clock.GetUtcNow() >= action.RetryUntil)
                {
                    var reason = action.Review is not null || action.Approval is not null
                        ? AgentStopReason.WriteRejected : AgentStopReason.IdempotencyExpired;
                    return state.Replace(action with
                    {
                        Status = WriteStatus.Rejected
                    }).Finish(loop.Stop(reason));
                }

                return state.Replace(action with
                {
                    Status = WriteStatus.Ready
                }).Finish(loop);

            case WriteOutcome.Pending when receipt!.CheckAfter is { } wake && wake > clock.GetUtcNow()
                && wake <= action.LookupUntil:
                return state.Replace(action with
                {
                    Status = WriteStatus.Pending,
                    CheckAfter = wake
                }).Finish(loop);

            default:
                return state.Replace(action with
                {
                    Status = WriteStatus.Uncertain
                }).Finish(loop);
        }
    }
}
