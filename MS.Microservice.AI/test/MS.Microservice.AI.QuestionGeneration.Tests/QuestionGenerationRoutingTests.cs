using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.AI.OpenAI;
using MS.Microservice.AI.QuestionGeneration.Contracts;
using MS.Microservice.AI.QuestionGeneration.Pipeline;
using MS.Microservice.AI.QuestionGeneration.Serialization;

namespace MS.Microservice.AI.QuestionGeneration.Tests;

public sealed class QuestionGenerationRoutingTests
{
    private readonly SystemTextJsonQuestionContract contract = new();

    [Fact]
    public async Task FormatFallbackCostsExtraSendsButOnlyOneDraftAttemptAndIsCachedPerModel()
    {
        var draft = contract.Serialize(TestData.Candidate());
        var review = contract.Serialize(TestData.AcceptEvaluation());
        using var transport = new Transport(
            Error(HttpStatusCode.BadRequest, "unsupported response_format"),
            Error(HttpStatusCode.BadRequest, "unsupported response_format"),
            Completion(contract.Serialize(TestData.Candidate(stem: ""))),
            Completion(draft),
            Completion(review),
            Completion(draft),
            Completion(review));
        using var services = CreateServices(transport);

        var first = await GenerateAsync(services);

        Assert.True(first.Accepted);
        Assert.Equal(3, first.ModelCalls);
        Assert.Equal(9, first.TotalTokens);
        Assert.Equal([QuestionGenerationAttemptStage.Draft, QuestionGenerationAttemptStage.Repair,
            QuestionGenerationAttemptStage.Review], first.Attempts.Select(attempt => attempt.Stage));
        Assert.Equal([("draft", "json_schema"), ("draft", "json_object"), ("draft", "text"),
            ("repair", "json_schema"), ("review", "json_schema")], transport.Requests);

        var firstSends = transport.Requests.Count;
        var second = await GenerateAsync(services);

        Assert.True(second.Accepted);
        Assert.Equal(2, second.ModelCalls);
        Assert.Equal(6, second.TotalTokens);
        Assert.Equal([("draft", "text"), ("review", "json_schema")], transport.Requests.Skip(firstSends));
    }

    [Fact]
    public async Task InvalidSchemaDoesNotDowngradeTheNextDraftOnTheSameModel()
    {
        using var transport = new Transport(
            Error(HttpStatusCode.BadRequest, "Invalid schema for response_format: keyword 'oneOf' is not supported."),
            Completion(contract.Serialize(TestData.Candidate())),
            Completion(contract.Serialize(TestData.AcceptEvaluation())));
        using var services = CreateServices(transport);

        var first = await GenerateAsync(services);

        Assert.Equal(QuestionGenerationStopReason.DraftFailed, first.StopReason);
        Assert.Equal(AIErrorCodes.InvalidRequest, Assert.Single(first.Attempts).Failure?.Code);
        Assert.Equal(("draft", "json_schema"), Assert.Single(transport.Requests));

        var second = await GenerateAsync(services);

        Assert.True(second.Accepted);
        Assert.Equal([("draft", "json_schema"), ("draft", "json_schema"), ("review", "json_schema")], transport.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "unsupported response_format", QuestionModelFailureKind.Permanent)]
    [InlineData(HttpStatusCode.BadRequest, "Invalid type in json_schema", QuestionModelFailureKind.Permanent)]
    [InlineData(HttpStatusCode.TooManyRequests, "rate limit", QuestionModelFailureKind.Transient)]
    public async Task RequestErrorsRespectScenarioRetryLimitAndDoNotChangeFormat(
        HttpStatusCode status, string message, QuestionModelFailureKind failure)
    {
        using var transport = new Transport(Error(status, message));
        using var services = CreateServices(transport);

        var result = await GenerateAsync(services);

        Assert.Equal(QuestionGenerationStopReason.DraftFailed, result.StopReason);
        Assert.Equal(failure, Assert.Single(result.Attempts).Failure?.Kind);
        Assert.Equal(("draft", "json_schema"), Assert.Single(transport.Requests));
    }

    [Theory]
    [InlineData("length", QuestionModelFailureKind.Truncated)]
    [InlineData("refusal", QuestionModelFailureKind.Refusal)]
    [InlineData("unknown", QuestionModelFailureKind.InvalidStructuredOutput)]
    [InlineData("fenced", QuestionModelFailureKind.InvalidStructuredOutput)]
    [InlineData("extraRoot", QuestionModelFailureKind.InvalidStructuredOutput)]
    public async Task InvalidDraftStillFailsAfterFallingBackToText(string fault, QuestionModelFailureKind failure)
    {
        var json = contract.Serialize(TestData.Candidate());
        var response = fault switch
        {
            "length" => Completion(json, finish: "length"),
            "refusal" => Completion(json, refusal: "blocked"),
            "unknown" => Completion(json[..^1] + ",\"unknown\":true}"),
            "fenced" => Completion($"```json\n{json}\n```"),
            "extraRoot" => Completion(json + " {}"),
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        using var transport = new Transport(
            Error(HttpStatusCode.BadRequest, "unsupported response_format"),
            Error(HttpStatusCode.BadRequest, "unsupported response_format"),
            response);
        using var services = CreateServices(transport);

        var result = await GenerateAsync(services);

        Assert.False(result.Accepted);
        Assert.Null(result.Candidate);
        Assert.Equal(failure, Assert.Single(result.Attempts).Failure?.Kind);
        Assert.Equal([("draft", "json_schema"), ("draft", "json_object"), ("draft", "text")], transport.Requests);
    }

    private static Task<QuestionGenerationResult> GenerateAsync(ServiceProvider services) =>
        services.GetRequiredService<IQuestionGenerationHarness>().GenerateAsync(
            TestData.Context(), TestData.Blueprint(), new QuestionGenerationBudget(maxFormatRetriesPerStage: 0));

    private static ServiceProvider CreateServices(HttpMessageHandler transport)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Providers:OpenAI:ApiKey"] = "offline-test",
            ["AI:Providers:OpenAI:BaseAddress"] = "https://offline.invalid/v1/",
            ["AI:Providers:OpenAI:MaxRetryAttempts"] = "2",
            ["AI:Models:Chat:QuestionGenerationDraft:Provider"] = "OpenAI",
            ["AI:Models:Chat:QuestionGenerationDraft:Model"] = "draft",
            ["AI:Models:Chat:QuestionGenerationDraft:MaxRetryAttempts"] = "0",
            ["AI:Models:Chat:QuestionGenerationRepair:Provider"] = "OpenAI",
            ["AI:Models:Chat:QuestionGenerationRepair:Model"] = "repair",
            ["AI:Models:Chat:QuestionGenerationReview:Provider"] = "OpenAI",
            ["AI:Models:Chat:QuestionGenerationReview:Model"] = "review"
        }).Build();
        var services = new ServiceCollection();
        services.AddMicroserviceAI(configuration).AddOpenAI();
        services.AddHttpClient(OpenAIProviderDefaults.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => transport);
        services.AddQuestionGeneration().AddDefinition<ShortAnswerDefinition>();
        return services.BuildServiceProvider();
    }

    private static HttpResponseMessage Error(HttpStatusCode status, string message) =>
        new(status)
        {
            Content = JsonContent.Create(new
            {
                error = new
                {
                    message
                }
            })
        };

    private static HttpResponseMessage Completion(string content, string finish = "stop", string? refusal = null) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                choices = new[] { new { message = new { role = "assistant", content, refusal }, finish_reason = finish } },
                usage = new
                {
                    prompt_tokens = 2,
                    completion_tokens = 1,
                    total_tokens = 3
                }
            })
        };

    // 在 SDK 发送处计数，才能发现一次逻辑调用中的格式降级和意外重试。
    private sealed class Transport(params HttpResponseMessage[] replies) : HttpMessageHandler
    {
        internal List<(string? Model, string? Format)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            var messages = body.GetProperty("messages");
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            var contextId = TestData.Context().ContextId;
            Assert.DoesNotContain(contextId, messages[0].GetProperty("content").GetString());
            Assert.Contains(contextId, messages[1].GetProperty("content").GetString());
            var format = body.TryGetProperty("response_format", out var responseFormat)
                ? responseFormat.GetProperty("type").GetString()
                : "text";
            Requests.Add((body.GetProperty("model").GetString(), format));
            return replies[Requests.Count - 1];
        }
    }
}
