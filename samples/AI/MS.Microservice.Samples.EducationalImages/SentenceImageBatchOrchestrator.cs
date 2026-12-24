using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.Logging;
using MS.Microservice.AI.Abstractions;
using MS.Microservice.Samples.EducationalImages.Building;
using MS.Microservice.Samples.EducationalImages.Models;

namespace MS.Microservice.Samples.EducationalImages;

/// <summary>按场景分组生成句子配图，每组独立维护参考图。</summary>
public class SentenceImageBatchOrchestrator(
    ISceneGroupingAgent sceneGroupingAgent,
    ImageGenerationOrchestrator generationOrchestrator,
    ILogger<SentenceImageBatchOrchestrator> logger)
{
    // Lockstep 同时只允许一个运行占用这张图。仅缓存一张空闲图，并发请求各用独立实例。
    private static Workflow? idleGraph;

    /// <summary>按组内顺序生成或编辑图片，按原行的 OrderIndex 返回结果。</summary>
    /// <remarks>独立生成的补图不会替换组内参考图。取消后不再请求下一张图片。</remarks>
    public async Task<IReadOnlyList<SentenceImageBatchGenerationResult>> GenerateBatchAsync(
        IReadOnlyList<WordImageRow> rows,
        AIImageGenerationRequest? generationOverrides = null,
        ImageEditGenerationOverrides? editOverrides = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (rows.Count == 0)
        {
            return [];
        }

        var groups = await sceneGroupingAgent.GroupAsync(rows, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var batch = new Batch(generationOrchestrator, logger, generationOverrides, editOverrides, ct);
        var byId = rows.ToLookup(row => row.RowId);
        foreach (var group in groups.Groups)
        {
            var members = group.RowIds.Select(id => byId[id].FirstOrDefault()).OfType<WordImageRow>()
                .OrderBy(row => row.OrderIndex);
            var first = true;
            foreach (var row in members)
            {
                batch.Pending.Enqueue(new Item(group, row, first));
                first = false;
            }
        }

        var graph = Interlocked.Exchange(ref idleGraph, null) ?? Build();
        await using (var run = await InProcessExecution.Lockstep.RunAsync(graph, batch).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (run.OutgoingEvents.OfType<WorkflowErrorEvent>().FirstOrDefault()?.Exception is { } error)
            {
                var cause = error is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : error;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
            }

            if (!run.OutgoingEvents.OfType<WorkflowOutputEvent>().Any())
            {
                throw new InvalidOperationException("批处理未完成。");
            }
        }

        Interlocked.CompareExchange(ref idleGraph, graph, null);

        return [.. batch.Results.OrderBy(pair => pair.Order).Select(pair => pair.Result)];
    }

    private static Workflow Build()
    {
        Func<Batch, Batch> select = batch => batch.SelectRow();
        Func<Batch, CancellationToken, ValueTask<Batch>> generate = (batch, _) => batch.GenerateAsync();
        Func<Batch, CancellationToken, ValueTask<Batch>> edit = (batch, _) => batch.EditAsync();
        Func<Batch, bool> finish = _ => true;
        var next = select.BindAsExecutor("nextRow", threadsafe: true);
        var text = generate.BindAsExecutor("generate", threadsafe: true);
        var reference = edit.BindAsExecutor("edit", threadsafe: true);
        var output = finish.BindAsExecutor("orderedResults", threadsafe: true);

        void Route(SwitchBuilder branches) => branches
            .AddCase<Batch>(b => b!.Pending.Count == 0, [output])
            .AddCase<Batch>(b => b!.Delta is not null, [reference])
            .WithDefault([text]);

        return new WorkflowBuilder(next)
            .AddSwitch(next, Route)
            .AddSwitch(text, Route)
            .AddSwitch(reference, Route)
            .WithOutputFrom(output)
            .Build();
    }

    private sealed record Item(VisualContextGroup Group, WordImageRow Row, bool First);

    private sealed class Batch(ImageGenerationOrchestrator images, ILogger logger,
        AIImageGenerationRequest? generation, ImageEditGenerationOverrides? edit, CancellationToken token)
    {
        internal readonly Queue<Item> Pending = new();
        internal readonly List<(int Order, SentenceImageBatchGenerationResult Result)> Results = [];
        internal SentenceImageEditDelta? Delta;
        private string? referenceUrl;

        internal Batch SelectRow()
        {
            token.ThrowIfCancellationRequested();
            Delta = null;
            if (!Pending.TryPeek(out var item))
            {
                return this;
            }

            if (item.First)
            {
                referenceUrl = null;
            }
            else if (referenceUrl is not null && images.CanEditReference &&
                item.Group.FindMember(item.Row.RowId)?.EditDelta is { } delta &&
                SentenceImageEditPromptBuilder.CanUseReferenceEdit(delta))
            {
                Delta = delta;
            }

            return this;
        }

        internal async ValueTask<Batch> GenerateAsync()
        {
            token.ThrowIfCancellationRequested();
            var item = Pending.Dequeue();
            var scene = SentenceImageContinuityPromptBuilder.BuildSceneContext(item.Group, item.Group.FindMember(item.Row.RowId));
            var result = await images.GenerateFromTextAsync($"{item.Row.English} {scene}", generation, token).ConfigureAwait(false);
            if (item.First && SentenceImageReferenceEditPolicy.ShouldUseReferenceEdit(item.Group))
            {
                referenceUrl = ImageUrl(result.ImageResponse);
                if (referenceUrl is null)
                {
                    logger.LogWarning("场景组 {GroupId} 的首图没有地址，后续图片将独立生成。", item.Group.GroupId);
                }
            }

            return Record(item, result.RichPrompt, result.SafePrompt, result.ImageResponse, null, false);
        }

        internal async ValueTask<Batch> EditAsync()
        {
            token.ThrowIfCancellationRequested();
            var item = Pending.Dequeue();
            var result = await images.GenerateFromReferenceEditDeltaAsync(Delta!, referenceUrl!, edit, token).ConfigureAwait(false);
            if (!result.ReusedSourceImage && ImageUrl(result.ImageResponse) is { } url)
            {
                referenceUrl = url;
            }

            return Record(item, result.RichPrompt, result.SafePrompt, result.ImageResponse,
                result.ReferenceImageUrl, result.ReusedSourceImage);
        }

        private Batch Record(Item item, string? rich, string? safe, AIImageResponse response, string? source, bool reused)
        {
            Results.Add((item.Row.OrderIndex, new SentenceImageBatchGenerationResult
            {
                RowId = item.Row.RowId,
                SceneGroupId = item.Group.GroupId,
                RichPrompt = rich,
                SafePrompt = safe,
                ImageResponse = response,
                UsedReferenceEdit = source is not null && !reused,
                ReusedSourceImage = reused,
                ReferenceImageUrl = source,
                ContextConfidence = item.Group.Confidence
            }));
            return SelectRow();
        }

        private static string? ImageUrl(AIImageResponse response) =>
            response.Images.FirstOrDefault(image => !string.IsNullOrWhiteSpace(image.Url))?.Url;
    }
}
