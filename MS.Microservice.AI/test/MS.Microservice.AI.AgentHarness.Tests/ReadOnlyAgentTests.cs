using MS.Microservice.AI.AgentHarness.Abstractions;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.Tests;

public sealed class ReadOnlyAgentTests
{
    private const string Item = "part-42";
    private static readonly ReadTool Lookup = new("primary", Item);

    [Fact]
    public async Task NewFeedbackAllowsOneRecheckOfTheSameFact()
    {
        var model = new ScriptedModel(context => context.Observations.Count switch
        {
            0 => Lookup,
            1 when context.Feedback is null => new SubmitAnswer("99", [2]),
            1 => Lookup,
            _ => new SubmitAnswer("12", [context.Observations[^1].Number])
        });
        var tool = new LookupTool("primary", _ => "12");
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 6);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Accepted, result.StopReason);
        Assert.Equal(2, tool.Queries.Count);
        Assert.Equal("12", result.Answer!.Answer);
    }

    [Fact]
    public async Task CorrectingTheCitationIsProgressEvenWhenTheClaimStaysTheSame()
    {
        var proposals = new Queue<AgentProposal>([
            new ReadTool("primary", "other-A"),
            new ReadTool("primary", "other-B"),
            Lookup,
            new SubmitAnswer("12", [2]),
            new SubmitAnswer("12", [4]),
            new SubmitAnswer("12", [6])
        ]);
        var model = new ScriptedModel(_ => proposals.Dequeue());
        var tool = new LookupTool("primary", _ => "12");
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 9);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Accepted, result.StopReason);
        Assert.Equal(6, Assert.Single(result.Answer!.EvidenceSteps));
    }

    [Theory]
    [InlineData("12", "12", 3)]
    [InlineData(null, "7", 5)]
    public async Task SameGoalFollowsDifferentPathsBasedOnTheObservation(
        string? primaryStock, string expectedStock, int expectedSteps)
    {
        var primary = new LookupTool("primary", _ => primaryStock);
        var backup = new LookupTool("backup", _ => "7");
        var model = new ScriptedModel(context => context.Observations.LastOrDefault() switch
        {
            null => new ReadTool("primary", context.Goal),
            { Value: null } => new ReadTool("backup", context.Goal),
            var found => new SubmitAnswer(found.Value, [found.Number])
        });
        var loop = new ReadOnlyAgent(model, [primary, backup], new StockVerifier(), maxSteps: 5);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Accepted, result.StopReason);
        Assert.Equal(expectedStock, result.Answer!.Answer);
        Assert.Equal(expectedSteps, result.Steps.Length);
        Assert.Equal(Enumerable.Range(1, expectedSteps), result.Steps.Select(step => step.Number));
        Assert.Equal([Item], primary.Queries);
        Assert.Equal(primaryStock is null ? new[] { Item } : [], backup.Queries);
        Assert.Empty(model.Calls[0].Observations);
        Assert.Equal<string>(["primary", "backup"], model.Calls[0].AvailableTools);
        Assert.Equal(expectedSteps, model.Calls.Count + primary.Queries.Count + backup.Queries.Count);
        var evidence = Assert.IsType<ToolObservation>(result.Steps[^2]);
        Assert.Equal(evidence.Number, Assert.Single(result.Answer.EvidenceSteps));
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("12", 1)]
    [InlineData("12", 99)]
    public async Task EmptyOrForgedEvidenceCannotReachAcceptance(string? stock, int citation)
    {
        var verifier = new StockVerifier();
        var model = new ScriptedModel(context => context.Observations.IsEmpty
            ? Lookup
            : new SubmitAnswer("12", [citation]));
        var loop = new ReadOnlyAgent(model, [new LookupTool("primary", _ => stock)], verifier, maxSteps: 10);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.NoProgress, result.StopReason);
        Assert.Null(result.Answer);
        Assert.Equal(0, verifier.Calls);
        Assert.Equal(4, result.Steps.Length);
        Assert.NotNull(model.Calls[^1].Feedback);
    }

    [Fact]
    public async Task RepeatedSubmissionWithoutEvidenceStopsEvenWhenTheModelInsists()
    {
        var model = new ScriptedModel(_ => new SubmitAnswer("12", []));
        var loop = new ReadOnlyAgent(model, [], new StockVerifier(), maxSteps: 10);

        var result = await loop.RunAsync(Item);

        Assert.Null(result.Answer);
        Assert.Equal(AgentStopReason.NoProgress, result.StopReason);
        Assert.Equal(2, model.Calls.Count);
    }

    [Fact]
    public async Task ValidReferenceWithWrongAnswerRequiresIndependentVerificationAndCorrection()
    {
        var verifier = new StockVerifier();
        var model = new ScriptedModel(context => context.Observations.IsEmpty
            ? Lookup
            : new SubmitAnswer(context.Feedback is null ? "99" : "12", [2]));
        var tool = new LookupTool("primary", _ => "12");
        var loop = new ReadOnlyAgent(model, [tool], verifier, maxSteps: 4);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Accepted, result.StopReason);
        Assert.Equal("12", result.Answer!.Answer);
        Assert.Equal(2, verifier.Calls);
        Assert.Single(tool.Queries);
        var rejected = Assert.IsType<DecisionStep>(result.Steps[2]);
        Assert.Equal(GoalVerdict.Revise, rejected.Verification!.Verdict);
        Assert.Equal(rejected.Verification.Feedback, model.Calls[^1].Feedback);
    }

    [Fact]
    public async Task UnknownToolStopsWithoutDispatch()
    {
        var tool = new LookupTool("primary", _ => "12");
        var model = new ScriptedModel(_ => new ReadTool("unregistered", Item));
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 10);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.InvalidProposal, result.StopReason);
        Assert.Single(result.Steps);
        Assert.Empty(tool.Queries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("12")]
    public async Task RepeatedReadWithoutNewFactsStopsBeforeBudgetRunsOut(string? stock)
    {
        var model = new ScriptedModel(_ => Lookup);
        var tool = new LookupTool("primary", _ => stock);
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 10);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.NoProgress, result.StopReason);
        Assert.Equal(4, result.Steps.Length);
        Assert.Equal(2, tool.Queries.Count);
        Assert.Equal(2, model.Calls.Count);
        Assert.Null(result.Answer);
    }

    [Fact]
    public async Task SameReadCanMakeProgressWhenEvidenceChanges()
    {
        var values = new Queue<string?>([null, "12"]);
        var tool = new LookupTool("primary", _ => values.Dequeue());
        var model = new ScriptedModel(context => context.Observations.LastOrDefault()?.Value is { } value
            ? new SubmitAnswer(value, [context.Observations[^1].Number])
            : Lookup);
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 5);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Accepted, result.StopReason);
        Assert.Equal("12", result.Answer!.Answer);
        Assert.Equal(5, result.Steps.Length);
        Assert.Empty(values);
    }

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(4, 2, 2)]
    [InlineData(5, 3, 2)]
    public async Task StepLimitIsCheckedBeforeEveryModelOrToolCall(int limit, int decisions, int reads)
    {
        var model = new ScriptedModel(context => new ReadTool("primary", $"key-{context.Observations.Count}"));
        var tool = new LookupTool("primary", query => query);
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), limit);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.StepLimitReached, result.StopReason);
        Assert.Equal(limit, result.Steps.Length);
        Assert.Equal(decisions, model.Calls.Count);
        Assert.Equal(reads, tool.Queries.Count);
        Assert.Null(result.Answer);
    }

    [Fact]
    public async Task RepeatedFeedbackCannotKeepReopeningTheSameQuery()
    {
        var model = new ScriptedModel(context =>
            context.Observations.IsEmpty || context.Feedback is not null
                ? Lookup
                : new SubmitAnswer("99", [context.Observations[^1].Number]));
        var tool = new LookupTool("primary", _ => "12");
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 12);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.NoProgress, result.StopReason);
        Assert.Equal(3, tool.Queries.Count);
        Assert.Null(result.Answer);
    }

    [Fact]
    public async Task ARealObservationCannotCoverForAForgedReference()
    {
        var verifier = new StockVerifier();
        var model = new ScriptedModel(context => context.Observations.IsEmpty
            ? Lookup
            : new SubmitAnswer("12", [2, 99]));
        var loop = new ReadOnlyAgent(model, [new LookupTool("primary", _ => "12")], verifier, maxSteps: 4);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.NoProgress, result.StopReason);
        Assert.Equal(0, verifier.Calls);
        Assert.Null(result.Answer);
    }

    [Fact]
    public async Task RequestingHelpStopsWithoutClaimingSuccess()
    {
        var request = new RequestHelp("缺少必要的查询资料。");
        var model = new ScriptedModel(_ => request);
        var loop = new ReadOnlyAgent(model, [], new StockVerifier(), maxSteps: 3);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.HelpRequested, result.StopReason);
        Assert.Equal(request, Assert.IsType<DecisionStep>(Assert.Single(result.Steps)).Proposal);
        Assert.Null(result.Answer);
    }

    [Fact]
    public async Task FinalRejectionDoesNotAskForAnotherDecision()
    {
        var model = new ScriptedModel(context => context.Observations.IsEmpty
            ? Lookup
            : new SubmitAnswer("12", [2]));
        var tool = new LookupTool("primary", _ => "12");
        var loop = new ReadOnlyAgent(model, [tool], new RejectingVerifier(), maxSteps: 10);

        var result = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Rejected, result.StopReason);
        Assert.Equal(2, model.Calls.Count);
        Assert.Null(result.Answer);
    }

    [Fact]
    public async Task CancellationBeforeTheFirstDecisionSkipsTheModel()
    {
        var model = new ScriptedModel(_ => Lookup);
        var loop = new ReadOnlyAgent(model, [], new StockVerifier(), maxSteps: 1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => loop.RunAsync(Item, new CancellationToken(canceled: true)));
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task CancellationDuringTheLastReadTakesPrecedenceOverTheStepLimit()
    {
        using var cancellation = new CancellationTokenSource();
        var model = new ScriptedModel(_ => Lookup);
        var tool = new LookupTool("primary", _ =>
        {
            cancellation.Cancel();
            return "12";
        });
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.RunAsync(Item, cancellation.Token));
        Assert.Single(model.Calls);
        Assert.Single(tool.Queries);
    }

    [Fact]
    public async Task CancellationAfterDecisionPreventsToolCall()
    {
        using var cancellation = new CancellationTokenSource();
        var tool = new LookupTool("primary", _ => "12");
        var model = new ScriptedModel(_ =>
        {
            cancellation.Cancel();
            return Lookup;
        });
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.RunAsync(Item, cancellation.Token));
        Assert.Empty(tool.Queries);
    }

    [Fact]
    public async Task ReusingTheLoopStartsWithFreshObservationsAndBudget()
    {
        var tool = new LookupTool("primary", _ => "12");
        var model = new ScriptedModel(context => context.Observations.IsEmpty
            ? Lookup
            : new SubmitAnswer("12", [2]));
        var loop = new ReadOnlyAgent(model, [tool], new StockVerifier(), maxSteps: 3);

        var first = await loop.RunAsync(Item);
        var next = await loop.RunAsync(Item);

        Assert.Equal(AgentStopReason.Accepted, first.StopReason);
        Assert.Equal(AgentStopReason.Accepted, next.StopReason);
        Assert.Equal(2, tool.Queries.Count);
        Assert.Empty(model.Calls[2].Observations);
    }
}
