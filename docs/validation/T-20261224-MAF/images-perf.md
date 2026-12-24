# 教育图片批处理复测

在 c14aa89 与 P5 提交分别建立 artifacts/maf/p5/perf 目录，保存以下 perf.csproj 和 Program.cs。用 dotnet publish artifacts/maf/p5/perf -c Release -o artifacts/maf/p5/base 发布基线。候选输出到 new 目录。串行运行两个目录内的 perf.dll。场景和提示词固定，每次媒体调用模拟等待 25 ms。每批三行，预热 10 批，再取 100 批排序后第 50 和 95 项。峰值为进程工作集，含预热。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../../../samples/AI/MS.Microservice.Samples.EducationalImages/MS.Microservice.Samples.EducationalImages.csproj" />
  </ItemGroup>
</Project>
```

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.Samples.EducationalImages;
using MS.Microservice.Samples.EducationalImages.Building;
using MS.Microservice.Samples.EducationalImages.Models;
using System.Diagnostics;
using System.Text.Json;

var client = new Media();
var images = new ImageGenerationOrchestrator(new Prompts(), client, [client], NullLogger<ImageGenerationOrchestrator>.Instance);
var batch = new SentenceImageBatchOrchestrator(client, images, NullLogger<SentenceImageBatchOrchestrator>.Instance);
WordImageRow[] rows = [new() { RowId = 1, OrderIndex = 1, English = "box" },
    new() { RowId = 2, OrderIndex = 2, English = "apple" }, new() { RowId = 3, OrderIndex = 3, English = "pear" }];
List<double> times = [];
for (int i = -10; i < 100; i++)
{
    var timer = Stopwatch.StartNew();
    var results = await batch.GenerateBatchAsync(rows);
    var elapsed = timer.Elapsed.TotalMilliseconds;
    if (results.Count != 3 || results[2].ReferenceImageUrl != "https://example.invalid/b" ||
        client.Generated != i + 11 || client.Edited != (i + 11) * 2)
    {
        throw new InvalidOperationException();
    }

    if (i >= 0)
    {
        times.Add(elapsed);
    }
}

times.Sort();
Console.WriteLine(JsonSerializer.Serialize(new
{
    p50 = times[49],
    p95 = times[94],
    peak = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0,
    client.Generated,
    client.Edited,
    times
}));

sealed class Prompts : WordImagePromptPipeline
{
    public Prompts() : base(null!, null!) { }
    public override Task<(string?, string?)> GeneratePromptsAsync(string t, CancellationToken ct = default) =>
        Task.FromResult<(string?, string?)>((t, t));
}

sealed class Media : IAIImageGenerationClient, IReferenceImageEditClient, ISceneGroupingAgent
{
    public int Generated;
    public int Edited;
    public Task<SceneGroupingResult> GroupAsync(IReadOnlyList<WordImageRow> rows, CancellationToken ct = default) =>
        Task.FromResult(new SceneGroupingResult
        {
            Groups = [new VisualContextGroup
            {
                GroupId = "g",
                GroupType = "object_drill",
                RowIds = [1, 2, 3],
                Members = [new() { RowId = 1 }, Member(2, "box", "apple"), Member(3, "apple", "pear")]
            }],
            UncertainRowIds = []
        });

    private static VisualContextMember Member(long id, string from, string to) => new()
    {
        RowId = id,
        EditDelta = new SentenceImageEditDelta
        {
            RowId = id,
            ReferenceRowId = id - 1,
            Confidence = 0.95,
            Operations = [new() { Operation = "replace", From = from, To = to }]
        }
    };

    public ValueTask<AIImageResponse> GenerateAsync(AIImageGenerationRequest r, CancellationToken ct = default)
    {
        Generated++;
        return Reply("a", ct);
    }

    public ValueTask<AIImageResponse> EditReferenceAsync(ReferenceImageEditRequest r, CancellationToken ct = default)
    {
        Edited++;
        return Reply(Edited % 2 == 1 ? "b" : "c", ct);
    }

    private static async ValueTask<AIImageResponse> Reply(string name, CancellationToken ct)
    {
        await Task.Delay(25, ct);
        return new AIImageResponse
        {
            Provider = "fake",
            Model = "fake",
            Images = [new() { Url = "https://example.invalid/" + name }]
        };
    }
}
```
