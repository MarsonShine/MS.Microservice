using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness.Tests;

internal sealed class WriteScenario : IWriteHandler, IResultReview, IGoalVerifier, IDisposable
{
    internal const string Id = "request";
    internal static readonly AgentIdentity Actor = new("tenant", "operator", "bot");
    internal static readonly AgentIdentity Reviewer = new("tenant", "auditor", "desk");
    internal static readonly ToolContract Contract =
        new("save", "v1", "保存已经核对的内容", value => value is "A" or "B", receipt => receipt.StartsWith("saved-"))
        {
            ModelValue = value => value
        };

    private readonly TestDirectory directory = new();
    internal string SnapshotPath => directory.SnapshotPath(new RunKey("write", Actor, Id));
    internal readonly TestAccess Access = new();
    internal readonly ManualClock Clock = new();
    internal readonly Dictionary<Guid, string> Records = [];
    internal readonly List<WriteRequest> Sends = [];
    internal readonly List<WriteRequest> Checks = [];
    internal readonly List<AgentContext> Decisions = [];
    internal AgentLimits Limits = new(10, 5, 0, 3, TimeSpan.FromHours(1));
    internal WritePolicy Policy = new(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10), 2);
    internal Func<WriteRequest, ValueTask<WriteReceipt>>? Send;
    internal Func<WriteRequest, WriteReceipt>? Lookup;
    internal Func<WriteRequest, string, bool>? Match;
    internal Func<AgentContext, AgentProposal>? Decide;

    internal AgentDefinition Definition(MutationTool? registration = null) => new(
        "write", "v1", Limits, Access, this, [registration ?? new SafeWriteTool(Contract, this, Policy)],
        new ScriptedModel(context =>
        {
            Decisions.Add(context);
            if (Decide is not null)
            {
                return Decide(context);
            }

            return context.Writes.Count == 0 ? new WriteTool("save", "A")
                : new SubmitAnswer(context.Writes[^1].Value, [context.Writes[^1].Number]);
        }), resultReview: this);

    internal AgentWorkflowHost Open(MutationTool? registration = null) =>
        new(Definition(registration), Actor, directory.Open(), Clock);

    internal async Task<RunSnapshot> StartAsync()
    {
        var kernel = Open();
        var start = await kernel.StartAsync(Id, "save-item", "input");
        return await kernel.RunAsync(Id, start.Version);
    }

    internal static WriteReceipt Receipt(WriteRequest request, WriteOutcome outcome, string? value = null) =>
        new(request.OperationId, request.Digest(), outcome, value);

    public WritePlan Prepare(AgentContext context, string argument) =>
        new("item", "target", "v1", argument, "保存 " + argument);

    public ValueTask<WriteReceipt> ExecuteAsync(WriteRequest request, CancellationToken token)
    {
        Sends.Add(request);
        return Send is null ? ValueTask.FromResult(Apply(request)) : Send(request);
    }

    internal WriteReceipt Apply(WriteRequest request)
    {
        Records.Add(request.OperationId, "saved-" + request.Plan.Payload);
        return Receipt(request, WriteOutcome.Confirmed, Records[request.OperationId]);
    }

    public ValueTask<WriteReceipt> LookupAsync(WriteRequest request, CancellationToken token)
    {
        Checks.Add(request);
        var result = Lookup?.Invoke(request) ?? (Records.TryGetValue(request.OperationId, out var saved)
            ? Receipt(request, WriteOutcome.Confirmed, saved) : Receipt(request, WriteOutcome.Unknown));
        return ValueTask.FromResult(result);
    }

    public bool Matches(WriteRequest request, string value) =>
        Match?.Invoke(request, value) ?? value == "saved-" + request.Plan.Payload;

    public bool CanReview(AgentIdentity reviewer, WriteRequest request) => reviewer == Reviewer;

    public GoalVerification Verify(AgentContext context, SubmitAnswer candidate) =>
        context.Writes.Any(w => candidate.EvidenceSteps.Contains(w.Number) && candidate.Answer == w.Value)
            ? new(GoalVerdict.Accepted) : new(GoalVerdict.Rejected);

    public void Dispose() => directory.Dispose();
}
