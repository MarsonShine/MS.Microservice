using System.Text.Json;
using MS.Microservice.AI.AgentHarness;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.Contracts.Domain;

namespace MS.Microservice.Samples.Contracts;

public sealed class ContractDemo : IAgentAuthorization
{
    private const string Domain = "contracts";
    private static readonly AgentIdentity Reviewer = new("tenant", "operator", "bot");
    private readonly RunKey scope;
    private readonly AgentInputReference input;
    private readonly string original;
    private readonly List<string> calls = [];

    public AgentWorkflowHost Workflow
    {
        get;
    }

    public IReadOnlyList<string> Calls => calls;

    public ContractDemo(IRunStore store, string requestId, ContractFile file, IModelGateway? model = null)
    {
        scope = new RunKey(Domain, Reviewer, requestId);
        original = JsonSerializer.Serialize(file);
        input = AgentInputReference.Create(file.Id, file.Version, original);
        var contract = ToolContract.ForJson<ClauseQuery>(ClauseQuery.Tool, "1",
            "查询本次审核的付款天数。Section 为 main、addendum 或 confirmation，Field 为 PaymentDays。",
            query => query.Section is "main" or "addendum" or "confirmation" && !string.IsNullOrWhiteSpace(query.Field),
            value => PaymentClause.FromJson(value) is { Days: > 0 } clause && clause.Version == file.Version &&
                IsIdentifier(clause.Version) && IsIdentifier(clause.Reference)) with
        {
            ModelArgument = argument => argument,
            ModelValue = PaymentClause.ForModel
        };
        var lookup = new QueryTool(contract, new ClauseLookup(file, calls), TimeSpan.FromSeconds(3));
        var limits = new AgentLimits(16, 8, 8, 5, TimeSpan.FromMinutes(2));
        var definition = new AgentDefinition(Domain, "1", limits, this, new ContractRules(), [lookup],
            model: model ?? new ContractModel())
        {
            LoadInput = LoadAsync,
            MaxContextCharacters = 4096
        };
        Workflow = new AgentWorkflowHost(definition, Reviewer, store);
    }

    public Task<RunSnapshot> StartAsync(CancellationToken token = default) =>
        Workflow.StartWithInputAsync(scope.RequestId, ContractRules.Goal, input, token);

    public async Task<RunReplay> RunAsync(CancellationToken token = default)
    {
        var start = await StartAsync(token);
        await Workflow.RunAsync(scope.RequestId, start.Version, token);
        return await Workflow.ReplayAsync(scope.RequestId, token);
    }

    public bool CanRun(AgentIdentity actor, string domain) => actor == Reviewer && domain == Domain;

    /// <summary>判断审核人能否查询合同的付款天数。</summary>
    /// <remarks>参数为 null 时只检查是否展示查询工具。实际查询只能读取 PaymentDays 字段。</remarks>
    public bool CanUse(AgentIdentity actor, string domain, string tool, string? argument) =>
        CanRun(actor, domain) && tool == ClauseQuery.Tool &&
        (argument is null || ClauseQuery.FromJson(argument).Field == ClauseQuery.Payment);

    // 归档版本和条款编号采用 v2、C-7 这样的格式。它们会原样交给模型，不能夹带自由文本。
    private static bool IsIdentifier(string? value)
    {
        if (value is not { Length: >= 2 and <= 32 } || !char.IsAsciiLetter(value[0]))
        {
            return false;
        }

        var start = value[1] == '-' ? 2 : 1;
        return value.Length > start && value.Skip(start).All(char.IsAsciiDigit);
    }

    private ValueTask<string?> LoadAsync(RunKey key, AgentInputReference reference, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // 重启时仍要匹配原请求和归档版本。即使版本号相同，内核还会核对内容标识。
        var found = key == scope && input.Id == reference.Id && input.Version == reference.Version;
        return ValueTask.FromResult(found ? original : null);
    }

    private sealed class ClauseLookup(ContractFile file, List<string> calls) : IReadOnlyTool
    {
        public string Name => ClauseQuery.Tool;

        public ValueTask<string?> ReadAsync(string query, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var section = ClauseQuery.FromJson(query).Section;
            calls.Add(section);
            var clause = file.Find(section);
            return ValueTask.FromResult(clause is null ? null : JsonSerializer.Serialize(clause));
        }
    }
}
