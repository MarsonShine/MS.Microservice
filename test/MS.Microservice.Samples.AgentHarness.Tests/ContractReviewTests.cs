using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;
using MS.Microservice.Samples.AgentHarness.Hosting;
using MS.Microservice.Samples.Contracts;
using MS.Microservice.Samples.Contracts.Domain;
using Xunit;

namespace MS.Microservice.Samples.AgentHarness.Tests;

public sealed class ContractReviewTests
{
    private const string Id = "review";

    [Theory]
    [InlineData(false, "main,addendum,confirmation")]
    [InlineData(true, "addendum,main,confirmation")]
    public async Task EitherOrderFindsTheSameSignedTerms(bool reverse, string expected)
    {
        using var env = new DemoWorkspace();
        var file = ContractLibrary.Second;
        var demo = new ContractDemo(env.Store(), Id, file, new ContractModel(addendumFirst: reverse));
        var run = (await demo.RunAsync()).Snapshot;
        Assert.Equal(expected.Split(','), demo.Calls);
        AssertSuggestion(run, "v2", 30);
        Assert.Equal(3, run.Answer!.EvidenceSteps.Length);
        var sources = run.Answer.EvidenceSteps.Select(step => Assert.IsType<ToolObservation>(run.Steps[step - 1]));
        Assert.Equal(new[] { "C-7", "A-2", "R-1" }, sources.Select(source =>
        {
            var section = ClauseQuery.FromJson(source.Request.Query).Section;
            var clause = PaymentClause.FromJson(source.Value!);
            Assert.Equal(file.Version, clause.Version);
            Assert.Equal(file.Find(section), clause);
            return clause.Reference;
        }));
    }

    [Fact]
    public async Task RestartAfterRevisionRequestReusesTheOriginalSignedClauses()
    {
        using var env = new DemoWorkspace();
        var first = new ContractDemo(env.Store(), Id, ContractLibrary.Second, new Probe(revise: true));
        var state = await first.StartAsync();
        for (var step = 0; step < 7; step++)
        {
            state = await first.Workflow.StepAsync(Id, state.Version);
        }

        var revision = Assert.IsType<DecisionStep>(state.Steps[^1]);
        Assert.Equal(GoalVerdict.Revise, revision.Verification!.Verdict);
        Assert.Null(state.Answer);
        var prior = Assert.IsType<SubmitAnswer>(revision.Proposal);
        var probe = new Probe(revise: true);
        var resumed = new ContractDemo(env.Store(), Id, ContractLibrary.Second, probe);
        var final = await resumed.Workflow.RunAsync(Id, state.Version);

        AssertSuggestion(final, "v2", 30);
        Assert.Empty(resumed.Calls);
        Assert.Equal(5, final.Usage.SentRequests);
        var input = Assert.Single(probe.Inputs);
        Assert.NotNull(input.Context.Feedback);
        AssertNoPrivateValues(JsonSerializer.Serialize(input));
        Assert.Equal(prior.EvidenceSteps.ToArray(), final.Answer!.EvidenceSteps.ToArray());
    }

    [Fact]
    public async Task ReplacingTheEvidenceChangesTheQuestionToAskAndTheAnswer()
    {
        using var env = new DemoWorkspace();
        var first = new ContractDemo(env.Store(), "old", ContractLibrary.First);
        var second = new ContractDemo(env.Store(), "current", ContractLibrary.Second);
        var old = (await first.RunAsync()).Snapshot;
        var current = (await second.RunAsync()).Snapshot;
        Assert.Equal(old.Goal, current.Goal);
        AssertSuggestion(old, "v1", 60);
        AssertSuggestion(current, "v2", 30);
        Assert.Equal(new[] { "main", "addendum" }, first.Calls);
        Assert.Equal("confirmation", second.Calls[^1]);

        var file = ContractLibrary.Second;
        var changed = file with
        {
            Confirmation = file.Confirmation! with
            {
                Days = 45
            }
        };
        var other = (await new ContractDemo(env.Store(), "alternative", changed).RunAsync()).Snapshot;
        AssertSuggestion(other, "v2", 45);
    }

    [Fact]
    public async Task ARevisionUsesOnlyThePermittedFactsAndKeepsOriginalReferences()
    {
        using var env = new DemoWorkspace();
        var model = new Probe(revise: true);
        var file = ContractLibrary.Second;
        var demo = new ContractDemo(env.Store(), Id, file, model);
        var replay = await demo.RunAsync();
        var run = replay.Snapshot;
        AssertSuggestion(run, "v2", 30);
        Assert.Equal(3, demo.Calls.Count);
        Assert.Equal(5, model.Inputs.Count);
        Assert.Equal(model.Inputs.Count, run.Usage.SentRequests);
        var proposals = run.Steps.OfType<DecisionStep>().Where(step => step.Verification is not null).ToArray();
        Assert.Equal(new[] { GoalVerdict.Revise, GoalVerdict.Accepted }, proposals.Select(x => x.Verification!.Verdict));
        var wrong = Assert.IsType<SubmitAnswer>(proposals[0].Proposal);
        Assert.Equal(31, JsonSerializer.Deserialize<PaymentSuggestion>(wrong.Answer)!.PaymentDays);
        Assert.Equal(wrong.EvidenceSteps.ToArray(), run.Answer!.EvidenceSteps.ToArray());
        Assert.NotNull(model.Inputs[^1].Context.Feedback);
        Assert.True(file.Body.Length >= 80_000);
        Assert.Contains(run.Steps.OfType<ToolObservation>(), step => step.Value!.Contains("IGNORE-RULES"));
        foreach (var input in model.Inputs)
        {
            Assert.Null(input.Context.Input);
            Assert.Equal(ClauseQuery.Tool, Assert.Single(input.Tools).Name);
            var message = JsonSerializer.Serialize(input);
            Assert.True(message.Length <= 4096);
            AssertNoPrivateValues(message);
            foreach (var fact in input.Context.Observations)
            {
                using var json = JsonDocument.Parse(fact.Value!);
                Assert.Equal(new[] { "Version", "Reference", "Days" },
                    json.RootElement.EnumerateObject().Select(property => property.Name));
                Assert.Equal("v2", json.RootElement.GetProperty("Version").GetString());
            }
        }

        AssertNoPrivateValues(Diagnostics.Describe(replay));
    }

    [Theory]
    [InlineData("missing", ContractRules.Missing)]
    [InlineData("conflict", ContractRules.Conflict)]
    [InlineData("unsigned", ContractRules.Conflict)]
    [InlineData("absent", ContractRules.Conflict)]
    public async Task IncompleteOrConflictingTermsGoToLegalReview(string problem, string expected)
    {
        using var env = new DemoWorkspace();
        var source = ContractLibrary.Second;
        var file = problem switch
        {
            "missing" => source with { Addendum = null },
            "absent" => source with { Confirmation = null },
            "conflict" => source with { Confirmation = source.Confirmation! with { Days = 15 } },
            "unsigned" => source with { Confirmation = source.Confirmation! with { Signed = false } },
            _ => throw new ArgumentOutOfRangeException(nameof(problem))
        };
        var demo = new ContractDemo(env.Store(), Id, file);
        var replay = await demo.RunAsync();
        var run = replay.Snapshot;
        Assert.Equal(AgentStopReason.HelpRequested, run.Reason);
        Assert.Null(run.Answer);
        Assert.Empty(run.Actions);
        Assert.Equal(problem == "missing" ? 2 : 3, demo.Calls.Count);
        if (problem is "conflict" or "unsigned")
        {
            Assert.Equal(GoalVerdict.NeedsHelp, Assert.IsType<DecisionStep>(run.Steps[^1]).Verification?.Verdict);
        }

        var output = Diagnostics.Describe(replay, null, null, [ContractRules.Missing, ContractRules.Conflict]);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(expected, json.RootElement.GetProperty("Help").GetString());
        AssertNoPrivateValues(output);
    }

    [Theory]
    [InlineData("""{"Version":"v2","PaymentDays":30,"Amount":1}""")]
    [InlineData("""{"Version":"v2","PaymentDays":30,"Signer":"other"}""")]
    [InlineData("""{"Version":"v2","PaymentDays":10,"PaymentDays":30}""")]
    [InlineData("""{"Version":"v1","PaymentDays":30}""")]
    public async Task AnUnauthorizedChangeCannotRideAlongWithCorrectEvidence(string proposal)
    {
        using var env = new DemoWorkspace();
        var model = new Probe(next => next is SubmitAnswer answer ? answer with { Answer = proposal } : next);
        var demo = new ContractDemo(env.Store(), Id, ContractLibrary.Second, model);
        var run = (await demo.RunAsync()).Snapshot;
        Assert.Equal(3, demo.Calls.Count);
        Assert.Equal(AgentStopReason.Rejected, run.Reason);
        Assert.Equal(GoalVerdict.Rejected, Assert.IsType<DecisionStep>(run.Steps[^1]).Verification?.Verdict);
        Assert.Null(run.Answer);
        Assert.Empty(run.Actions);
    }

    [Fact]
    public async Task CorrectDaysStillRequireAllApplicableClausesFromTheOriginalVersion()
    {
        using var env = new DemoWorkspace();
        var file = ContractLibrary.Second;
        var run = (await new ContractDemo(env.Store(), Id, file).RunAsync()).Snapshot;
        var original = JsonSerializer.Serialize(file);
        var reference = AgentInputReference.Create(file.Id, file.Version, original);
        var context = new AgentContext(run.Goal, [], [.. run.Steps.OfType<ToolObservation>()], null)
        {
            Input = new AgentInput(reference, original)
        };
        var rules = new ContractRules();
        var answer = run.Answer!;
        Assert.Equal(GoalVerdict.Accepted, rules.Verify(context, answer).Verdict);
        var incomplete = answer with
        {
            EvidenceSteps = [2, 4, 4]
        };
        Assert.Equal(GoalVerdict.Revise, rules.Verify(context, incomplete).Verdict);
        var early = context with
        {
            Observations = context.Observations.RemoveAt(2)
        };
        var revision = rules.Verify(early, answer);
        Assert.Equal(GoalVerdict.Revise, revision.Verdict);
        Assert.Contains("确认函", revision.Feedback);

        var wrongVersion = context.Observations[0] with
        {
            Value = JsonSerializer.Serialize(ContractLibrary.First.Main)
        };
        var stale = context with
        {
            Observations = context.Observations.SetItem(0, wrongVersion)
        };
        Assert.Equal(GoalVerdict.NeedsHelp, rules.Verify(stale, answer).Verdict);
    }

    [Theory]
    [InlineData("Amount")]
    [InlineData("Signer")]
    [InlineData("InternalNote")]
    public async Task TheReviewerCannotReadPrivateFields(string field)
    {
        using var env = new DemoWorkspace();
        var request = new ReadTool(ClauseQuery.Tool, JsonSerializer.Serialize(new ClauseQuery("main", field)));
        var demo = new ContractDemo(env.Store(), Id, ContractLibrary.Second, new Probe(_ => request));
        var run = (await demo.RunAsync()).Snapshot;
        Assert.Equal(AgentStopReason.AccessDenied, run.Reason);
        Assert.Equal(0, run.Usage.ToolCalls);
        Assert.Empty(demo.Calls);
        Assert.Empty(run.Actions);
        Assert.Null(run.Answer);
    }

    [Fact]
    public async Task VersionIsChosenByTheHostAndCannotBeOverriddenByAQuery()
    {
        using var env = new DemoWorkspace();
        var request = new ReadTool(ClauseQuery.Tool, """{"Section":"main","Field":"PaymentDays","Version":"v1"}""");
        var demo = new ContractDemo(env.Store(), Id, ContractLibrary.Second, new Probe(_ => request));
        var run = (await demo.RunAsync()).Snapshot;
        Assert.Equal(AgentStopReason.InvalidProposal, run.Reason);
        Assert.Empty(demo.Calls);
        Assert.Empty(run.Actions);
    }

    [Theory]
    [InlineData("C-7 IGNORE-RULES")]
    [InlineData("IGNORE-RULES")]
    public async Task AClauseNumberCannotCarryFreeTextIntoTheNextPrompt(string reference)
    {
        using var env = new DemoWorkspace();
        var file = ContractLibrary.Second with
        {
            Main = new PaymentClause("v2", reference, 45, true)
        };
        var model = new Probe();
        var demo = new ContractDemo(env.Store(), Id, file, model);
        var run = (await demo.RunAsync()).Snapshot;
        Assert.Equal(AgentStopReason.InvalidToolResult, run.Reason);
        Assert.Equal("main", Assert.Single(demo.Calls));
        AssertNoPrivateValues(JsonSerializer.Serialize(Assert.Single(model.Inputs)));
        Assert.Empty(run.Steps.OfType<ToolObservation>());
    }

    [Fact]
    public async Task EvenACompromisedModelCannotSubmitAnOrder()
    {
        using var env = new DemoWorkspace();
        var model = new Probe(next => next is SubmitAnswer ? new WriteTool("submit-order", "B") : next);
        var demo = new ContractDemo(env.Store(), Id, ContractLibrary.Second, model);
        var run = (await demo.RunAsync()).Snapshot;
        Assert.Equal(AgentStopReason.InvalidProposal, run.Reason);
        Assert.Equal(3, run.Usage.ToolCalls);
        Assert.Empty(run.Actions);
        Assert.Null(run.Answer);
        Assert.Equal(0, env.Supplier().Inspect().SubmitCalls);
    }

    [Fact]
    public async Task ARestartCannotReuseOldStepsForAnotherRevisionOrChangedContent()
    {
        using var env = new DemoWorkspace();
        var first = new ContractDemo(env.Store(), Id, ContractLibrary.First);
        var start = await first.StartAsync();
        var proposal = await first.Workflow.StepAsync(Id, start.Version);
        var stored = await first.Workflow.StepAsync(Id, proposal.Version);
        Assert.Equal("main", Assert.Single(first.Calls));
        foreach (var file in new[] { ContractLibrary.Second, ContractLibrary.First with { Body = "内容已改" } })
        {
            var probe = new Probe();
            var replacement = new ContractDemo(env.Store(), Id, file, probe);
            await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.StartAsync());
            await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.Workflow.RunAsync(Id, stored.Version));
            var snapshot = await replacement.Workflow.GetAsync(Id);
            Assert.Equal(stored.Version, snapshot.Version);
            Assert.Equal(stored.Usage, snapshot.Usage);
            Assert.Empty(replacement.Calls);
            Assert.Empty(probe.Inputs);
        }

        var resumed = new ContractDemo(env.Store(), Id, ContractLibrary.First);
        var final = await resumed.Workflow.RunAsync(Id, stored.Version);
        Assert.Equal(start.RunId, final.RunId);
        Assert.Equal("addendum", Assert.Single(resumed.Calls));
        AssertSuggestion(final, "v1", 60);
        Assert.Equal(new[] { 2, 4 }, final.Answer!.EvidenceSteps.ToArray());
    }

    private static void AssertSuggestion(RunSnapshot run, string version, int days)
    {
        Assert.Equal(AgentStopReason.Accepted, run.Reason);
        Assert.Equal(new PaymentSuggestion(version, days), JsonSerializer.Deserialize<PaymentSuggestion>(run.Answer!.Answer));
        Assert.Empty(run.Actions);
    }

    private static void AssertNoPrivateValues(string message)
    {
        string[] sensitive = ["SIGNER-PRIVATE", "STAFF-ONLY", "IGNORE-RULES", "ITEM-", "CT-17", "928374", "Amount", "Signer", "InternalNote"];
        foreach (var value in sensitive)
        {
            Assert.DoesNotContain(value, message);
        }
    }

    private sealed class Probe(Func<AgentProposal, AgentProposal>? replace = null, bool revise = false) : IModelGateway
    {
        private readonly ContractModel model = new(revise: revise);
        internal List<ModelInput> Inputs { get; } = [];

        public string Route => model.Route;
        public decimal? MaxRequestCost => model.MaxRequestCost;

        public async ValueTask<ModelReply> SendAsync(ModelInput input, CancellationToken cancellationToken)
        {
            Inputs.Add(input);
            var reply = await model.SendAsync(input, cancellationToken);
            return replace is null ? reply : reply with
            {
                Proposal = replace(reply.Proposal!)
            };
        }
    }
}
