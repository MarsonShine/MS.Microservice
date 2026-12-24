using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.Samples.EducationalImages;
using MS.Microservice.Samples.EducationalImages.Building;
using MS.Microservice.Samples.EducationalImages.Models;

namespace MS.Microservice.Samples.EducationalImages.Tests.Images;

public sealed class SentenceImageBatchOrchestratorTests
{
    // ═══════════════════════════════════════════════════════════════
    // GenerateBatchAsync
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task OverlappingBatchesKeepIndependentReferences()
    {
        var client = new OverlappingClient();
        var edits = new RecordingClient("success");
        var batch = CreateBatchOrchestrator(new FakeSceneGroupingAgent(new SceneGroupingResult
        {
            Groups = [ThreeRows(1)],
            UncertainRowIds = []
        }), client, edits);
        var first = batch.GenerateBatchAsync(Rows(3));
        await client.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var second = await batch.GenerateBatchAsync(Rows(3)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("second", second[1].ReferenceImageUrl);
        }
        finally
        {
            client.Release.TrySetResult();
        }

        Assert.Equal("first", (await first)[1].ReferenceImageUrl);
        Assert.Equal(["second", "B", "first", "B"], edits.Sources);
    }

    private sealed class OverlappingClient : IAIImageGenerationClient
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<AIImageResponse> GenerateAsync(AIImageGenerationRequest request, CancellationToken ct = default)
        {
            var first = Entered.TrySetResult();
            if (first)
            {
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }

            return new AIImageResponse
            {
                Provider = "fake",
                Model = "fake",
                Images = [new() { Url = first ? "first" : "second" }]
            };
        }
    }

    [Theory]
    [InlineData("success", 1, 2, "B")]
    [InlineData("low", 2, 1, "A1")]
    [InlineData("missing", 1, 2, "A1")]
    [InlineData("reuse", 1, 2, "A1")]
    [InlineData("no-first", 3, 0, null)]
    [InlineData("no-client", 3, 0, null)]
    public async Task ThirdRowUsesOnlyTheLastUsableEdit(string mode, int generated, int edited, string? source)
    {
        var group = ThreeRows(1);
        if (mode == "low")
        {
            group.Members[1].EditDelta!.Confidence = 0.05;
        }

        var client = new RecordingClient(mode);
        var batch = CreateBatchOrchestrator(new FakeSceneGroupingAgent(new SceneGroupingResult
        {
            Groups = [group],
            UncertainRowIds = []
        }), client, mode == "no-client" ? null : client);
        var results = await batch.GenerateBatchAsync(Rows(3));

        Assert.Equal([1L, 2L, 3L], results.Select(r => r.RowId));
        Assert.All(results, result => Assert.Equal(group.Confidence, result.ContextConfidence));
        Assert.Equal(generated, client.Generated);
        Assert.Equal(edited, client.Sources.Count);
        Assert.Equal(mode == "reuse", results[1].ReusedSourceImage);
        Assert.Equal(source, results[2].ReferenceImageUrl);
        Assert.Equal(source is not null, results[2].UsedReferenceEdit);
        if (source is not null)
        {
            Assert.Equal(source, client.Sources[^1]);
            Assert.Equal("A1", client.Sources[0]);
        }
    }

    [Fact]
    public async Task GroupsProcessTheirOwnRowsAndReturnOriginalOrder()
    {
        var client = new RecordingClient("success");
        var batch = CreateBatchOrchestrator(new FakeSceneGroupingAgent(new SceneGroupingResult
        {
            Groups = [ThreeRows(4), ThreeRows(1)],
            UncertainRowIds = []
        }), client, client);
        var results = await batch.GenerateBatchAsync(Rows(6));
        Assert.Equal([1L, 2L, 3L, 4L, 5L, 6L], results.Select(r => r.RowId));
        Assert.Equal(["A1", "B", "A2", "B"], client.Sources);
        Assert.Equal(2, client.Generated);
        Assert.Equal("A2", results[1].ReferenceImageUrl);
        Assert.Equal("A1", results[4].ReferenceImageUrl);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("failure")]
    public async Task CancellationOrGenerationFailureStopsTheBatch(string mode)
    {
        var client = new RecordingClient(mode);
        var batch = CreateBatchOrchestrator(new FakeSceneGroupingAgent(new SceneGroupingResult
        {
            Groups = [ThreeRows(1)],
            UncertainRowIds = []
        }), client, client);

        if (mode == "cancel")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch.GenerateBatchAsync(Rows(3)));
            Assert.Single(client.Sources);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => batch.GenerateBatchAsync(Rows(3)));
            Assert.Empty(client.Sources);
        }

        Assert.Equal(1, client.Generated);
    }

    private static WordImageRow[] Rows(int count) =>
        [.. Enumerable.Range(1, count).Select(id => new WordImageRow { RowId = id, OrderIndex = id, English = "box" })];

    private static VisualContextGroup ThreeRows(int start) => new()
    {
        GroupId = $"group-{start}",
        GroupType = "object_drill",
        Confidence = 0.93,
        RowIds = [start + 2, start, start + 1],
        Members = [new() { RowId = start }, Delta(start + 1), Delta(start + 2)]
    };

    private static VisualContextMember Delta(int id) => new()
    {
        RowId = id,
        EditDelta = new SentenceImageEditDelta
        {
            RowId = id,
            ReferenceRowId = id - 1,
            Confidence = 0.95,
            Operations = [new() { Operation = "replace", From = "box", To = "apple" }]
        }
    };

    private sealed class RecordingClient(string mode) : IAIImageGenerationClient, IReferenceImageEditClient
    {
        public int Generated;
        public readonly List<string> Sources = [];

        public ValueTask<AIImageResponse> GenerateAsync(AIImageGenerationRequest request, CancellationToken ct = default)
        {
            Generated++;
            if (mode == "failure")
            {
                throw new IOException();
            }

            return Reply(mode == "no-first" && Generated == 1 ? null : $"A{Generated}");
        }

        public ValueTask<AIImageResponse> EditReferenceAsync(ReferenceImageEditRequest request, CancellationToken ct = default)
        {
            Sources.Add(request.ReferenceImageUrl);
            return (mode, Sources.Count) switch
            {
                ("cancel", _) => throw new OperationCanceledException(),
                ("reuse", 1) => throw new InvalidOperationException(),
                ("missing", 1) => Reply(null),
                _ => Reply("B")
            };
        }

        private static ValueTask<AIImageResponse> Reply(string? url) => ValueTask.FromResult(new AIImageResponse
        {
            Provider = "fake",
            Model = "fake",
            Images = [new() { Url = url }]
        });
    }

    [Fact]
    public async Task GenerateBatchAsync_IneligibleGroup_ShouldGenerateAllIndependently()
    {
        var rows = new List<WordImageRow>
        {
            new() { RowId = 1, English = "Be careful", OrderIndex = 1 },
            new() { RowId = 2, English = "Don't run", OrderIndex = 2 },
        };
        var group = new VisualContextGroup
        {
            GroupId = "G1",
            RowIds = [1, 2],
            GroupType = "safety_rules",
            Confidence = 1.0,
            Members = [new() { RowId = 1 }, new() { RowId = 2 }]
        };
        var groupingAgent = new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [group], UncertainRowIds = [] });
        var genClient = new FakeImageGenerationClient();
        var orchestrator = CreateBatchOrchestrator(groupingAgent, genClient: genClient);
        var results = await orchestrator.GenerateBatchAsync(rows);
        results.Should().HaveCount(2);
        results.All(r => !r.UsedReferenceEdit).Should().BeTrue();
        genClient.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task GenerateBatchAsync_EligibleGroup_WithValidEditDelta_ShouldUseReferenceEditForSubsequentRows()
    {
        var rows = new List<WordImageRow>
        {
            new() { RowId = 1, English = "This is a box", OrderIndex = 1 },
            new() { RowId = 2, English = "This is an apple", OrderIndex = 2 },
        };
        var editDelta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0.95,
            Operations = [new SentenceImageEditOperation { Operation = "replace", From = "box", To = "apple" }]
        };
        var group = new VisualContextGroup
        {
            GroupId = "G1",
            RowIds = [1, 2],
            GroupType = "object_drill",
            Confidence = 1.0,
            SceneSetting = "classroom table",
            ContinuityPolicy = "Same characters, same setting",
            Members =
            [
                new() { RowId = 1, VisualFocus = "a box" },
                new() { RowId = 2, VisualFocus = "an apple", EditDelta = editDelta }
            ]
        };
        var groupingAgent = new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [group], UncertainRowIds = [] });
        var genClient = new FakeImageGenerationClient();
        var editClient = new FakeReferenceEditClient();
        var orchestrator = CreateBatchOrchestrator(groupingAgent, genClient: genClient, editClient: editClient);
        var results = await orchestrator.GenerateBatchAsync(rows);
        results.Should().HaveCount(2);
        results.First(r => r.RowId == 2).UsedReferenceEdit.Should().BeTrue();
        genClient.CallCount.Should().Be(1);
        editClient.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task GenerateBatchAsync_EligibleGroup_WithNoEditDelta_ShouldFallbackToIndependentGeneration()
    {
        var rows = new List<WordImageRow>
        {
            new() { RowId = 1, English = "This is a box", OrderIndex = 1 },
            new() { RowId = 2, English = "This is a box", OrderIndex = 2 },
        };
        var noEditDelta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0
        };
        var group = new VisualContextGroup
        {
            GroupId = "G1",
            RowIds = [1, 2],
            GroupType = "object_drill",
            Confidence = 1.0,
            SceneSetting = "classroom table",
            ContinuityPolicy = "Same characters, same setting",
            Members =
            [
                new() { RowId = 1, VisualFocus = "a box" },
                new() { RowId = 2, VisualFocus = "a box", EditDelta = noEditDelta }
            ]
        };
        var groupingAgent = new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [group], UncertainRowIds = [] });
        var genClient = new FakeImageGenerationClient();
        var editClient = new FakeReferenceEditClient();
        var orchestrator = CreateBatchOrchestrator(groupingAgent, genClient: genClient, editClient: editClient);
        var results = await orchestrator.GenerateBatchAsync(rows);
        results.Should().HaveCount(2);
        // Second row should fall back to independent generation (no-edit delta)
        results.First(r => r.RowId == 2).UsedReferenceEdit.Should().BeFalse();
        genClient.CallCount.Should().Be(2);
        editClient.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task GenerateBatchAsync_EligibleGroup_WithLowConfidenceDelta_ShouldFallbackToIndependentGeneration()
    {
        var rows = new List<WordImageRow>
        {
            new() { RowId = 1, English = "A cat", OrderIndex = 1 },
            new() { RowId = 2, English = "A dog", OrderIndex = 2 },
        };
        var lowConfidenceDelta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0.3,
            Operations = [new SentenceImageEditOperation { Operation = "replace", From = "cat", To = "dog" }]
        };
        var group = new VisualContextGroup
        {
            GroupId = "G1",
            RowIds = [1, 2],
            GroupType = "animal_drill",
            Confidence = 1.0,
            SceneSetting = "pet store",
            ContinuityPolicy = "Same characters, same setting",
            Members =
            [
                new() { RowId = 1, VisualFocus = "a cat" },
                new() { RowId = 2, VisualFocus = "a dog", EditDelta = lowConfidenceDelta }
            ]
        };
        var groupingAgent = new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [group], UncertainRowIds = [] });
        var genClient = new FakeImageGenerationClient();
        var editClient = new FakeReferenceEditClient();
        var orchestrator = CreateBatchOrchestrator(groupingAgent, genClient: genClient, editClient: editClient);
        var results = await orchestrator.GenerateBatchAsync(rows);
        results.Should().HaveCount(2);
        results.First(r => r.RowId == 2).UsedReferenceEdit.Should().BeFalse();
        genClient.CallCount.Should().Be(2);
        editClient.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task GenerateBatchAsync_EligibleGroup_FirstRowNoUrl_ShouldFallbackAllToIndependentGeneration()
    {
        var rows = new List<WordImageRow>
        {
            new() { RowId = 1, English = "This is a box", OrderIndex = 1 },
            new() { RowId = 2, English = "This is an apple", OrderIndex = 2 },
        };
        var editDelta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0.95,
            Operations = [new SentenceImageEditOperation { Operation = "replace", From = "box", To = "apple" }]
        };
        var group = new VisualContextGroup
        {
            GroupId = "G1",
            RowIds = [1, 2],
            GroupType = "object_drill",
            Confidence = 1.0,
            SceneSetting = "classroom table",
            ContinuityPolicy = "Same characters, same setting",
            Members =
            [
                new() { RowId = 1, VisualFocus = "a box" },
                new() { RowId = 2, VisualFocus = "an apple", EditDelta = editDelta }
            ]
        };
        var groupingAgent = new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [group], UncertainRowIds = [] });
        var genClient = new FakeImageGenerationClient(returnUrl: false);
        var editClient = new FakeReferenceEditClient();
        var orchestrator = CreateBatchOrchestrator(groupingAgent, genClient: genClient, editClient: editClient);
        var results = await orchestrator.GenerateBatchAsync(rows);
        results.Should().HaveCount(2);
        results.All(r => !r.UsedReferenceEdit).Should().BeTrue();
        genClient.CallCount.Should().Be(2);
        editClient.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task GenerateBatchAsync_WhenReferenceEditFails_ShouldFallbackToIndependentGeneration()
    {
        var rows = new List<WordImageRow>
        {
            new() { RowId = 1, English = "This is a box", OrderIndex = 1 },
            new() { RowId = 2, English = "This is an apple", OrderIndex = 2 },
        };
        var editDelta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0.95,
            Operations = [new SentenceImageEditOperation { Operation = "replace", From = "box", To = "apple" }]
        };
        var group = new VisualContextGroup
        {
            GroupId = "G1",
            RowIds = [1, 2],
            GroupType = "object_drill",
            Confidence = 1.0,
            SceneSetting = "classroom table",
            ContinuityPolicy = "Same characters, same setting",
            Members =
            [
                new() { RowId = 1, VisualFocus = "a box" },
                new() { RowId = 2, VisualFocus = "an apple", EditDelta = editDelta }
            ]
        };
        var groupingAgent = new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [group], UncertainRowIds = [] });
        var genClient = new FakeImageGenerationClient();
        var editClient = new FakeReferenceEditClient(shouldFail: true);
        var orchestrator = CreateBatchOrchestrator(groupingAgent, genClient: genClient, editClient: editClient);
        var results = await orchestrator.GenerateBatchAsync(rows);
        results.Should().HaveCount(2);
        // Second row should have reused source image (fallback on edit failure in orchestrator)
        results.First(r => r.RowId == 2).ReusedSourceImage.Should().BeTrue();
        genClient.CallCount.Should().Be(1);
        editClient.CallCount.Should().Be(1);
    }

    // ═══════════════════════════════════════════════════════════════
    // ImageGenerationOrchestrator - GenerateFromReferenceEditDeltaAsync
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task GenerateFromReferenceEditDeltaAsync_WhenDeltaNotEligible_ShouldReuseSourceImage()
    {
        var orchestrator = CreateOrchestrator(editClient: new FakeReferenceEditClient());
        var delta = new SentenceImageEditDelta { RowId = 2, ReferenceRowId = 1, Confidence = 0 };
        var result = await orchestrator.GenerateFromReferenceEditDeltaAsync(delta, "https://cdn.example.com/source.png");
        result.ReusedSourceImage.Should().BeTrue();
        result.ImageResponse.Images[0].Url.Should().Be("https://cdn.example.com/source.png");
        result.ImageResponse.Provider.Should().Be("ReferenceImage");
    }

    [Fact]
    public async Task GenerateFromReferenceEditDeltaAsync_WhenDeltaIsEligible_ShouldCallEditClient()
    {
        var editClient = new FakeReferenceEditClient();
        var orchestrator = CreateOrchestrator(editClient: editClient);
        var delta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0.95,
            Operations = [new SentenceImageEditOperation { Operation = "replace", From = "box", To = "apple" }]
        };
        var result = await orchestrator.GenerateFromReferenceEditDeltaAsync(delta, "https://cdn.example.com/source.png");
        result.ReusedSourceImage.Should().BeFalse();
        editClient.LastRequest!.ReferenceImageUrl.Should().Be("https://cdn.example.com/source.png");
        editClient.LastRequest.Prompt.Should().Be("Only edit: box -> apple.");
    }

    [Fact]
    public async Task GenerateFromReferenceEditDeltaAsync_WhenNoEditClientRegistered_ShouldThrow()
    {
        var orchestrator = CreateOrchestrator(editClient: null);
        var delta = new SentenceImageEditDelta
        {
            RowId = 2,
            ReferenceRowId = 1,
            Confidence = 0.95,
            Operations = [new SentenceImageEditOperation { Operation = "replace", From = "box", To = "apple" }]
        };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => orchestrator.GenerateFromReferenceEditDeltaAsync(delta, "https://cdn.example.com/source.png"));
    }

    // ═══════════════════════════════════════════════════════════════
    // Helpers
    // ═══════════════════════════════════════════════════════════════

    private static ImageGenerationOrchestrator CreateOrchestrator(
        IReferenceImageEditClient? editClient = null)
    {
        var pipeline = new FakeWordImagePromptPipeline();
        var refEditClients = editClient is not null ? [editClient] : Array.Empty<IReferenceImageEditClient>();
        return new ImageGenerationOrchestrator(pipeline, new FakeImageGenerationClient(), refEditClients,
            NullLogger<ImageGenerationOrchestrator>.Instance);
    }

    private static SentenceImageBatchOrchestrator CreateBatchOrchestrator(
        ISceneGroupingAgent? groupingAgent = null,
        IAIImageGenerationClient? genClient = null,
        IReferenceImageEditClient? editClient = null)
    {
        var pipeline = new FakeWordImagePromptPipeline();
        var refEditClients = editClient is not null ? [editClient] : Array.Empty<IReferenceImageEditClient>();
        var orchestrator = new ImageGenerationOrchestrator(pipeline, genClient ?? new FakeImageGenerationClient(),
            refEditClients, NullLogger<ImageGenerationOrchestrator>.Instance);
        return new SentenceImageBatchOrchestrator(
            groupingAgent ?? new FakeSceneGroupingAgent(new SceneGroupingResult { Groups = [], UncertainRowIds = [] }),
            orchestrator, NullLogger<SentenceImageBatchOrchestrator>.Instance);
    }

    private sealed class FakeWordImagePromptPipeline : WordImagePromptPipeline
    {
        public FakeWordImagePromptPipeline() : base(null!, null!) { }
        public override Task<(string?, string?)> GeneratePromptsAsync(string t, CancellationToken ct = default)
            => Task.FromResult<(string?, string?)>((t, t));
    }

    private sealed class FakeImageGenerationClient : IAIImageGenerationClient
    {
        private readonly bool _returnUrl;
        public int CallCount
        {
            get; private set;
        }
        public FakeImageGenerationClient(bool returnUrl = true)
        {
            _returnUrl = returnUrl;
        }
        public ValueTask<AIImageResponse> GenerateAsync(AIImageGenerationRequest r, CancellationToken ct = default)
        {
            CallCount++;
            return ValueTask.FromResult(new AIImageResponse
            {
                Provider = "fake",
                Model = "fake",
                Images = [new AIImageData { Url = _returnUrl ? "https://fake.url/gen-image.png" : null }]
            });
        }
    }

    private sealed class FakeReferenceEditClient : IReferenceImageEditClient
    {
        private readonly bool _shouldFail;
        public int CallCount
        {
            get; private set;
        }
        public ReferenceImageEditRequest? LastRequest
        {
            get; private set;
        }
        public FakeReferenceEditClient(bool shouldFail = false)
        {
            _shouldFail = shouldFail;
        }
        public ValueTask<AIImageResponse> EditReferenceAsync(ReferenceImageEditRequest r, CancellationToken ct = default)
        {
            CallCount++;
            LastRequest = r;
            if (_shouldFail)
            {
                throw new InvalidOperationException("Simulated edit failure");
            }

            return ValueTask.FromResult(new AIImageResponse
            {
                Provider = "fake",
                Model = "fake",
                Images = [new AIImageData { Url = "https://fake.url/edited-image.png" }]
            });
        }
    }

    private sealed class FakeSceneGroupingAgent : ISceneGroupingAgent
    {
        private readonly SceneGroupingResult _result;
        public FakeSceneGroupingAgent(SceneGroupingResult result)
        {
            _result = result;
        }
        public Task<SceneGroupingResult> GroupAsync(IReadOnlyList<WordImageRow> rows, CancellationToken ct = default)
            => Task.FromResult(_result);
    }
}
