using MS.Microservice.Search;

namespace MS.Microservice.Lab.Persistence.Tools;

/// <summary>Projects the Lab catalog to one index directory at a time.</summary>
public sealed class LabSearchProjection : IDisposable
{
    private readonly LabSearchCatalog _catalog;
    private readonly string _root;
    private readonly FileStream _ownership;
    private readonly SemaphoreSlim _writer = new(1);
    private readonly ReaderWriterLockSlim _indexLock = new();
    private DocumentSearchIndex? _index;

    public LabSearchProjection(LabSearchCatalog catalog, string directory)
    {
        _catalog = catalog;
        _root = Path.GetFullPath(directory);
        _ownership = catalog.Own();
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken token)
    {
        var state = await _catalog.GetStateAsync(token);
        if (request.Cursor is { } cursor && cursor.IndexOf('.') is 32 && Guid.TryParseExact(cursor[..32], "N", out _))
        {
            if (state.Generation != cursor[..32])
            {
                throw new SearchCursorExpiredException();
            }

            request = request with
            {
                Cursor = cursor[33..]
            };
        }

        var result = UseIndex(state, index => index.Search(request, token));
        return result.NextCursor is null ? result : result with
        {
            NextCursor = state.Generation + "." + result.NextCursor
        };
    }

    public Task SynchronizeAsync(long throughSequence, CancellationToken token) => DrainAsync(int.MaxValue, throughSequence, token);

    public Task RecoverPendingAsync(CancellationToken token) => DrainAsync(4, long.MaxValue, token);

    private async Task DrainAsync(int maximumPages, long throughSequence, CancellationToken token)
    {
        await _writer.WaitAsync(token);
        try
        {
            var state = await _catalog.GetStateAsync(token);
            for (var pageNumber = 0; pageNumber < maximumPages && state.Checkpoint < throughSequence; pageNumber++)
            {
                var page = await _catalog.ReadPageAsync(state.Checkpoint, currentOnly: false, token);
                if (page.Length == 0)
                {
                    return;
                }

                try
                {
                    UseIndex(state, index => Publish(index, page, token));
                }
                catch
                {
                    // ApplyBatch can leave an unpublished prefix. Close it before allowing another write.
                    ResetIndex();
                    throw;
                }

                var checkpoint = page[^1].Sequence;
                await _catalog.AdvanceAsync(state, checkpoint, token);
                state.Checkpoint = checkpoint;
            }
        }
        finally
        {
            _writer.Release();
        }
    }

    public static async Task<string> RebuildAsync(LabSearchCatalog catalog, string directory, bool rollback,
        CancellationToken token = default)
    {
        var root = Path.GetFullPath(directory);
        await using var ownership = catalog.Own();
        var state = await catalog.GetStateAsync(token);
        var generation = rollback
            ? state.PreviousGeneration ?? throw new InvalidOperationException("No prior search directory is available.")
            : Guid.NewGuid().ToString("N");
        var checkpoint = rollback ? state.PreviousCheckpoint : 0;
        using (var index = OpenIndex(root, generation, requireExisting: rollback))
        {
            while (true)
            {
                var page = await catalog.ReadPageAsync(checkpoint, currentOnly: !rollback, token);
                if (page.Length == 0)
                {
                    break;
                }

                var result = Publish(index, page, token);
                if (!rollback && result.Applied != page.Length)
                {
                    throw new InvalidDataException("The rebuilt index did not accept every current revision.");
                }

                checkpoint = page[^1].Sequence;
            }
        }

        await catalog.SwitchAsync(state, generation, checkpoint, token);
        return generation;
    }

    private TResult UseIndex<TResult>(LabSearchCatalog.IndexState state, Func<DocumentSearchIndex, TResult> operation)
    {
        while (true)
        {
            _indexLock.EnterReadLock();
            try
            {
                if (_index is not null)
                {
                    return operation(_index);
                }
            }
            finally
            {
                _indexLock.ExitReadLock();
            }

            _indexLock.EnterWriteLock();
            try
            {
                _index ??= OpenIndex(_root, state.Generation, requireExisting: state.Checkpoint > 0);
            }
            finally
            {
                _indexLock.ExitWriteLock();
            }
        }
    }

    private void ResetIndex()
    {
        _indexLock.EnterWriteLock();
        try
        {
            var previous = _index;
            _index = null;
            previous?.Dispose();
        }
        finally
        {
            _indexLock.ExitWriteLock();
        }
    }

    private static SearchBatchResult Publish(DocumentSearchIndex index, LabSearchCatalog.Revision[] page, CancellationToken token)
    {
        var result = index.ApplyBatch(page.Select(row => row.ToChange()), token);
        index.Publish(token);
        return result;
    }

    private static DocumentSearchIndex OpenIndex(string root, string generation, bool requireExisting)
    {
        if (!Guid.TryParseExact(generation, "N", out _))
        {
            throw new InvalidDataException("Invalid search generation in the catalog.");
        }

        return new(new()
        {
            DirectoryPath = Path.Combine(root, generation),
            RequireExistingIndex = requireExisting
        });
    }

    public void Dispose()
    {
        try
        {
            ResetIndex();
        }
        finally
        {
            _ownership.Dispose();
            _indexLock.Dispose();
            _writer.Dispose();
        }
    }
}
