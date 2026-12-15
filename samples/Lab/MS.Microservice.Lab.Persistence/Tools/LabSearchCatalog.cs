using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Core.IO;
using MS.Microservice.Search;

namespace MS.Microservice.Lab.Persistence.Tools;

/// <summary>Owns the document revisions that the Lab can use to rebuild its index.</summary>
public sealed class LabSearchCatalog
{
    private const int ApplicationId = 0x4D535343;
    private const int SchemaVersion = 1;
    // A row may hold up to two million UTF-16 characters. Eight rows fit the engine's page budget.
    private const int PageSize = 8;
    private readonly string _databasePath;
    private readonly string _connectionString;

    public LabSearchCatalog(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        _connectionString = ConnectionString(_databasePath, false);
    }

    internal FileStream Own() => new(_databasePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public static async Task InitializeAsync(string path, CancellationToken token = default)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using var connection = new SqliteConnection(ConnectionString(fullPath, true));
        await connection.OpenAsync(token);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA application_id";
        var application = (long)(await command.ExecuteScalarAsync(token))!;
        command.CommandText = "PRAGMA user_version";
        var version = (long)(await command.ExecuteScalarAsync(token))!;
        if (application == ApplicationId && version == SchemaVersion)
        {
            return;
        }

        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        if (application != 0 || version != 0 || (long)(await command.ExecuteScalarAsync(token))! != 0)
        {
            throw new InvalidOperationException("The SQLite file is not an empty or supported Lab search catalog.");
        }

        command.CommandText = $"""
            CREATE TABLE Revisions (
                Sequence INTEGER PRIMARY KEY AUTOINCREMENT, Scope TEXT NOT NULL, DocumentId TEXT NOT NULL,
                Version INTEGER NOT NULL, IsCurrent INTEGER NOT NULL, FileKey TEXT NULL, Source TEXT NULL,
                FileName TEXT NULL, Path TEXT NULL, Content TEXT NULL, LengthBytes INTEGER NOT NULL, ModifiedAtTicks INTEGER NULL
            );
            CREATE UNIQUE INDEX IX_Revisions_Current ON Revisions (Scope, DocumentId) WHERE IsCurrent;
            CREATE INDEX IX_Revisions_CurrentFile ON Revisions (Scope, FileKey) WHERE IsCurrent;
            CREATE INDEX IX_Revisions_CurrentSequence ON Revisions (Sequence) WHERE IsCurrent;
            CREATE TABLE RevokedFiles (Scope TEXT NOT NULL, FileKey TEXT NOT NULL, PRIMARY KEY (Scope, FileKey));
            CREATE TABLE SearchState (
                Id INTEGER PRIMARY KEY, Generation TEXT NOT NULL, Checkpoint INTEGER NOT NULL,
                PreviousGeneration TEXT NULL, PreviousCheckpoint INTEGER NOT NULL
            );
            INSERT INTO SearchState VALUES (1, $generation, 0, NULL, 0);
            PRAGMA application_id = {ApplicationId};
            PRAGMA user_version = {SchemaVersion};
            """;
        command.Parameters.AddWithValue("$generation", Guid.NewGuid().ToString("N"));
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task<long?> FindRecordedAsync(string scope, string documentId, long version, string source, CancellationToken token)
    {
        await using var database = Open();
        var current = await CurrentAsync(database, scope, documentId, token);
        if (current is null || current.Version < version)
        {
            return null;
        }

        if (current.Version == version && current.Source != source)
        {
            throw new SearchVersionConflictException(scope, documentId, version);
        }

        return current.Sequence;
    }

    public async Task<(long Sequence, SearchBatchResult Result)> RecordAsync(SearchChange change, string? fileKey,
        string? source, CancellationToken token)
    {
        DocumentSearchIndex.ValidateChange(change);
        var revisionSource = CatalogRevisionSource.Create(change.Document is not null, fileKey, source);
        if (revisionSource.IsDocument)
        {
            // Keep one higher version available for physical withdrawal.
            ArgumentOutOfRangeException.ThrowIfEqual(change.Version, long.MaxValue);
        }

        var validatedFileKey = revisionSource.FileKey;
        await using var database = Open();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        if (validatedFileKey is not null && await database.RevokedFiles.AnyAsync(
            file => file.Scope == change.Scope && file.FileKey == validatedFileKey, token))
        {
            throw new FileNotFoundException("索引源文件已撤回。");
        }

        var current = await CurrentAsync(database, change.Scope, change.DocumentId, token);
        if (current is not null && current.Version >= change.Version)
        {
            if (current.Version > change.Version)
            {
                return (current.Sequence, new(0, 1, 0));
            }

            if (current.Source != revisionSource.Source)
            {
                throw new SearchVersionConflictException(change.Scope, change.DocumentId, change.Version);
            }

            return (current.Sequence, new(0, 0, 1));
        }

        if (current is not null)
        {
            await database.Revisions.Where(row => row.Sequence == current.Sequence)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsCurrent, false), token);
        }

        var revision = Revision.From(change, revisionSource);
        database.Add(revision);
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return (revision.Sequence, new(1, 0, 0));
    }

    public async Task WithdrawFileAsync(string scope, string fileKey, CancellationToken token)
    {
        StoredFileKey.Validate(fileKey);
        await using var database = Open();
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        if (await database.RevokedFiles.AnyAsync(file => file.Scope == scope && file.FileKey == fileKey, token))
        {
            return;
        }

        var referenced = database.Revisions.Where(row => row.Scope == scope && row.FileKey == fileKey && row.IsCurrent);
        var revisions = await referenced.Select(row => new { row.DocumentId, row.Version }).ToArrayAsync(token);
        await referenced.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.IsCurrent, false), token);
        database.Add(new RevokedFile { Scope = scope, FileKey = fileKey });
        foreach (var row in revisions)
        {
            database.Add(Revision.From(SearchChange.Delete(scope, row.DocumentId, checked(row.Version + 1)),
                CatalogRevisionSource.Tombstone));
        }

        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task<bool> IsRevokedAsync(string scope, string fileKey, CancellationToken token)
    {
        StoredFileKey.Validate(fileKey);
        await using var database = Open();
        return await database.RevokedFiles.AnyAsync(file => file.Scope == scope && file.FileKey == fileKey, token);
    }

    internal async Task<IndexState> GetStateAsync(CancellationToken token)
    {
        await using var database = Open();
        return await database.SearchState.AsNoTracking().SingleAsync(token);
    }

    internal async Task<Revision[]> ReadPageAsync(long after, bool currentOnly, CancellationToken token)
    {
        await using var database = Open();
        var query = database.Revisions.AsNoTracking().Where(row => row.Sequence > after);
        if (currentOnly)
        {
            query = query.Where(row => row.IsCurrent);
        }

        return await query.OrderBy(row => row.Sequence).Take(PageSize).ToArrayAsync(token);
    }

    internal async Task AdvanceAsync(IndexState state, long checkpoint, CancellationToken token)
    {
        await using var database = Open();
        var updated = await MatchingState(database, state).ExecuteUpdateAsync(setters =>
            setters.SetProperty(row => row.Checkpoint, checkpoint), token);
        RequireUpdatedState(updated);
    }

    internal async Task SwitchAsync(IndexState state, string generation, long checkpoint, CancellationToken token)
    {
        await using var database = Open();
        var updated = await MatchingState(database, state).ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.Generation, generation).SetProperty(row => row.Checkpoint, checkpoint)
            .SetProperty(row => row.PreviousGeneration, state.Generation).SetProperty(row => row.PreviousCheckpoint, state.Checkpoint), token);
        RequireUpdatedState(updated);
    }

    private Database Open() => new(new DbContextOptionsBuilder<Database>().UseSqlite(_connectionString).Options);

    private static string ConnectionString(string path, bool create) => new SqliteConnectionStringBuilder
    {
        DataSource = Path.GetFullPath(path),
        Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
        Pooling = false
    }.ToString();

    private static Task<CurrentRevision?> CurrentAsync(Database database, string scope, string documentId, CancellationToken token)
        => database.Revisions.Where(row => row.Scope == scope && row.DocumentId == documentId && row.IsCurrent)
            .Select(row => new CurrentRevision(row.Sequence, row.Version, row.Source)).SingleOrDefaultAsync(token);

    private static IQueryable<IndexState> MatchingState(Database database, IndexState state) => database.SearchState
        .Where(row => row.Id == state.Id && row.Generation == state.Generation && row.Checkpoint == state.Checkpoint);

    private static void RequireUpdatedState(int updated)
    {
        if (updated != 1)
        {
            throw new InvalidOperationException("The active search index changed during this operation.");
        }
    }

    private sealed record CurrentRevision(long Sequence, long Version, string? Source);

    internal sealed class Revision
    {
        public long Sequence
        {
            get; set;
        }
        public string Scope { get; set; } = "";
        public string DocumentId { get; set; } = "";
        public long Version
        {
            get; set;
        }
        public bool IsCurrent
        {
            get; set;
        }
        public string? FileKey
        {
            get; set;
        }
        public string? Source
        {
            get; set;
        }
        public string? FileName
        {
            get; set;
        }
        public string? Path
        {
            get; set;
        }
        public string? Content
        {
            get; set;
        }
        public long LengthBytes
        {
            get; set;
        }
        public long? ModifiedAtTicks
        {
            get; set;
        }

        internal SearchChange ToChange() => FileName is null ? SearchChange.Delete(Scope, DocumentId, Version)
            : SearchChange.Upsert(new(Scope, DocumentId, Version, FileName, Path!, Content!, LengthBytes,
                ModifiedAtTicks is { } ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null));

        internal static Revision From(SearchChange change, CatalogRevisionSource source) => new()
        {
            Scope = change.Scope,
            DocumentId = change.DocumentId,
            Version = change.Version,
            IsCurrent = true,
            FileKey = source.FileKey,
            Source = source.Source,
            FileName = change.Document?.FileName,
            Path = change.Document?.Path,
            Content = change.Document?.Content,
            LengthBytes = change.Document?.LengthBytes ?? 0,
            ModifiedAtTicks = change.Document?.ModifiedAtUtc?.UtcTicks
        };
    }

    internal sealed class IndexState
    {
        public int Id
        {
            get; set;
        }
        public string Generation { get; set; } = "";
        public long Checkpoint
        {
            get; set;
        }
        public string? PreviousGeneration
        {
            get; set;
        }
        public long PreviousCheckpoint
        {
            get; set;
        }
    }

    private sealed class RevokedFile
    {
        public string Scope { get; set; } = "";
        public string FileKey { get; set; } = "";
    }

    private sealed class Database(DbContextOptions<Database> options) : DbContext(options)
    {
        internal DbSet<Revision> Revisions => Set<Revision>();
        internal DbSet<RevokedFile> RevokedFiles => Set<RevokedFile>();
        internal DbSet<IndexState> SearchState => Set<IndexState>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Revision>().ToTable("Revisions").HasKey(row => row.Sequence);
            modelBuilder.Entity<RevokedFile>().ToTable("RevokedFiles").HasKey(row => new { row.Scope, row.FileKey });
            modelBuilder.Entity<IndexState>().ToTable("SearchState").HasKey(row => row.Id);
        }
    }
}
