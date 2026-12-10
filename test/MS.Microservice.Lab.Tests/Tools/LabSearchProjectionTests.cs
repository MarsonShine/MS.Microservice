using Microsoft.Data.Sqlite;
using MS.Microservice.Core.IO;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.Search;

namespace MS.Microservice.Lab.Tests.Tools;

public sealed class LabSearchProjectionTests : IDisposable
{
    private const string Alice = "lab:alice";
    private const string Bob = "lab:bob";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ms-search-projection-");
    private string CatalogPath => Path.Combine(_root.FullName, "documents.db");
    private string IndexPath => Path.Combine(_root.FullName, "index");

    [Fact]
    public async Task RevisionRequiresBothSourceFieldsForDocumentsAndNeitherForTombstones()
    {
        var catalog = new LabSearchCatalog(CatalogPath);
        var file = StoredFileKey.Create(".txt");
        var invoice = Invoice(Alice, "report", 1);
        var tombstone = SearchChange.Delete(Alice, "report", 2);

        await Assert.ThrowsAsync<ArgumentNullException>("fileKey", () => Record(invoice, null, "original"));
        await Assert.ThrowsAsync<ArgumentNullException>("source", () => Record(invoice, file, null));
        await Assert.ThrowsAsync<ArgumentException>("source", () => Record(invoice, file, " "));
        await Assert.ThrowsAsync<ArgumentException>("fileKey", () => Record(invoice, " ", null));
        await Assert.ThrowsAsync<ArgumentException>("key", () => Record(invoice, "wrong-key", "original"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("change.Version",
            () => Record(Invoice(Alice, "report", long.MaxValue), file, "original"));
        foreach (var (fileKey, source) in new (string?, string?)[] { (file, null), (null, "original"), (file, "original") })
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(() => Record(tombstone, fileKey, source));
            Assert.Null(error.ParamName);
            Assert.Equal("A tombstone cannot reference an uploaded file.", error.Message);
        }
        Assert.False(File.Exists(CatalogPath));

        await LabSearchCatalog.InitializeAsync(CatalogPath);
        var first = await Record(invoice, file, "original");
        Assert.Equal(1, first.Result.Applied);
        Assert.Equal(first.Sequence, await catalog.FindRecordedAsync(Alice, "report", 1, "original", CancellationToken.None));
        var deleted = await Record(tombstone, null, null);
        Assert.Equal(1, deleted.Result.Applied);
        var repeated = await Record(tombstone, null, null);
        Assert.Equal((deleted.Sequence, 1), (repeated.Sequence, repeated.Result.Unchanged));

        Task<(long Sequence, SearchBatchResult Result)> Record(SearchChange change, string? fileKey, string? source)
            => catalog.RecordAsync(change, fileKey, source, CancellationToken.None);
    }

    [Fact]
    public async Task PublishedPageIsReplayedAfterRestartWhenCheckpointUpdateFails()
    {
        await LabSearchCatalog.InitializeAsync(CatalogPath);
        var catalog = new LabSearchCatalog(CatalogPath);
        await catalog.RecordAsync(Invoice(Alice, "april", 1), StoredFileKey.Create(".txt"), "april", CancellationToken.None);
        var last = await catalog.RecordAsync(Invoice(Alice, "may", 1), StoredFileKey.Create(".txt"), "may", CancellationToken.None);
        await ExecuteSqlAsync("""
            CREATE TRIGGER fail_checkpoint BEFORE UPDATE OF Checkpoint ON SearchState
            WHEN NEW.Checkpoint > OLD.Checkpoint
            BEGIN SELECT RAISE(ABORT, 'checkpoint write failed'); END;
            """);

        using (var projection = new LabSearchProjection(catalog, IndexPath))
        {
            var error = await Assert.ThrowsAsync<SqliteException>(() => projection.RecoverPendingAsync(CancellationToken.None));
            Assert.Contains("checkpoint write failed", error.Message);
            Assert.Equal(0L, (await catalog.GetStateAsync(CancellationToken.None)).Checkpoint);
            AssertInvoices(await projection.SearchAsync(FindInvoices(Alice), CancellationToken.None));
        }

        await ExecuteSqlAsync("DROP TRIGGER fail_checkpoint");
        var restartedCatalog = new LabSearchCatalog(CatalogPath);
        using var restarted = new LabSearchProjection(restartedCatalog, IndexPath);
        AssertInvoices(await restarted.SearchAsync(FindInvoices(Alice), CancellationToken.None));
        await restarted.RecoverPendingAsync(CancellationToken.None);
        Assert.Equal(last.Sequence, (await restartedCatalog.GetStateAsync(CancellationToken.None)).Checkpoint);
        AssertInvoices(await restarted.SearchAsync(FindInvoices(Alice), CancellationToken.None));
    }

    [Fact]
    public async Task FileWithdrawalSurvivesRebuildWithoutRemovingAnotherScopesDocument()
    {
        await LabSearchCatalog.InitializeAsync(CatalogPath);
        var catalog = new LabSearchCatalog(CatalogPath);
        var file = StoredFileKey.Create(".txt");
        await catalog.RecordAsync(Invoice(Alice, "report", 1), file, "alice-original", CancellationToken.None);
        var other = await catalog.RecordAsync(Invoice(Bob, "report", 1), file, "bob-original", CancellationToken.None);

        using (var projection = new LabSearchProjection(catalog, IndexPath))
        {
            await projection.SynchronizeAsync(other.Sequence, CancellationToken.None);
            Assert.Single((await projection.SearchAsync(FindInvoices(Alice), CancellationToken.None)).Items);
            await catalog.WithdrawFileAsync(Alice, file, CancellationToken.None);
            await projection.RecoverPendingAsync(CancellationToken.None);
            Assert.Empty((await projection.SearchAsync(FindInvoices(Alice), CancellationToken.None)).Items);
            Assert.Single((await projection.SearchAsync(FindInvoices(Bob), CancellationToken.None)).Items);
        }

        await LabSearchProjection.RebuildAsync(catalog, IndexPath, rollback: false);
        var restartedCatalog = new LabSearchCatalog(CatalogPath);
        using var restarted = new LabSearchProjection(restartedCatalog, IndexPath);
        Assert.True(await restartedCatalog.IsRevokedAsync(Alice, file, CancellationToken.None));
        Assert.False(await restartedCatalog.IsRevokedAsync(Bob, file, CancellationToken.None));
        await Assert.ThrowsAsync<FileNotFoundException>(() => restartedCatalog.RecordAsync(
            Invoice(Alice, "report", 3), file, "late-old-file", CancellationToken.None));
        var stale = await restartedCatalog.RecordAsync(Invoice(Alice, "report", 1), StoredFileKey.Create(".txt"),
            "late-old-revision", CancellationToken.None);
        Assert.Equal(1, stale.Result.Stale);
        Assert.Empty((await restarted.SearchAsync(FindInvoices(Alice), CancellationToken.None)).Items);
        Assert.Single((await restarted.SearchAsync(FindInvoices(Bob), CancellationToken.None)).Items);
    }

    private static SearchChange Invoice(string scope, string documentId, long version)
        => SearchChange.Upsert(new(scope, documentId, version, documentId + ".txt", "/" + documentId + ".txt",
            "invoice for " + documentId));

    private static SearchRequest FindInvoices(string scope)
        => new(scope, "invoice", SearchTarget.Content, CountMode: SearchCountMode.Exact, SnippetLength: 64);

    private static void AssertInvoices(SearchResult result)
    {
        Assert.Equal(2L, result.TotalHits);
        Assert.Collection(result.Items,
            hit => Assert.Equal(("april", 1L, "invoice for april"), (hit.DocumentId, hit.Version, hit.Snippet)),
            hit => Assert.Equal(("may", 1L, "invoice for may"), (hit.DocumentId, hit.Version, hit.Snippet)));
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = CatalogPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public void Dispose() => _root.Delete(recursive: true);
}
