using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MS.Microservice.Lab.Persistence.Tools;

public sealed class LabCsvDatabase(DbContextOptions<LabCsvDatabase> options) : DbContext(options)
{
    private const int SchemaVersion = 1;
    private const int ApplicationId = 0x4D534356;
    public DbSet<CsvImportRun> ImportRuns => Set<CsvImportRun>();
    public DbSet<ImportedCsvRow> ImportedRows => Set<ImportedCsvRow>();
    public DbSet<CsvJobArtifact> Artifacts => Set<CsvJobArtifact>();

    public static string ConnectionString(string path, bool create = false) => new SqliteConnectionStringBuilder
    {
        DataSource = Path.GetFullPath(path),
        Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
        Pooling = false
    }.ToString();

    public static async Task InitializeAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await using var connection = new SqliteConnection(ConnectionString(fullPath, create: true));
        await connection.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA application_id";
        var application = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        command.CommandText = "PRAGMA user_version";
        var version = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        if (application == ApplicationId && version == SchemaVersion)
        {
            return;
        }

        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
        if (application != 0 || version != 0 || (long)(await command.ExecuteScalarAsync(cancellationToken))! != 0)
        {
            throw new InvalidOperationException("The SQLite file is not an empty or supported Lab CSV database.");
        }

        command.CommandText = $"""
            CREATE TABLE ImportRuns (
                Scope TEXT NOT NULL, JobId TEXT NOT NULL, Written INTEGER NOT NULL, Rejected INTEGER NOT NULL,
                PRIMARY KEY (Scope, JobId)
            );
            CREATE TABLE ImportedRows (
                Scope TEXT NOT NULL, JobId TEXT NOT NULL, RowNumber INTEGER NOT NULL, ProductId INTEGER NOT NULL,
                Name TEXT NOT NULL, Quantity INTEGER NOT NULL, UnitPrice TEXT NOT NULL,
                PRIMARY KEY (Scope, JobId, RowNumber)
            );
            CREATE TABLE Artifacts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT, Scope TEXT NOT NULL, JobId TEXT NOT NULL,
                Attempt INTEGER NOT NULL, FileKey TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IX_Artifacts_Scope_JobId_Attempt ON Artifacts (Scope, JobId, Attempt);
            PRAGMA application_id = {ApplicationId};
            PRAGMA user_version = {SchemaVersion};
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public static async Task<bool> IsInitializedAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            await using var connection = new SqliteConnection(ConnectionString(path));
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA application_id";
            if ((long)(await command.ExecuteScalarAsync(token))! != ApplicationId)
            {
                return false;
            }

            command.CommandText = "PRAGMA user_version";
            return (long)(await command.ExecuteScalarAsync(token))! == SchemaVersion;
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 14 or 26)
        {
            return false;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CsvImportRun>().HasKey(run => new { run.Scope, run.JobId });
        modelBuilder.Entity<ImportedCsvRow>().HasKey(row => new { row.Scope, row.JobId, row.RowNumber });
        modelBuilder.Entity<CsvJobArtifact>().HasIndex(artifact => new { artifact.Scope, artifact.JobId, artifact.Attempt })
            .IsUnique();
    }
}

public sealed class CsvImportRun
{
    public string Scope { get; set; } = "";
    public Guid JobId
    {
        get; set;
    }
    public int Written
    {
        get; set;
    }
    public int Rejected
    {
        get; set;
    }
}

public sealed class ImportedCsvRow
{
    public string Scope { get; set; } = "";
    public Guid JobId
    {
        get; set;
    }
    public long RowNumber
    {
        get; set;
    }
    public int ProductId
    {
        get; set;
    }
    public string Name { get; set; } = "";
    public int Quantity
    {
        get; set;
    }
    public decimal UnitPrice
    {
        get; set;
    }
}

public sealed class CsvJobArtifact
{
    public long Id
    {
        get; set;
    }
    public string Scope { get; set; } = "";
    public Guid JobId
    {
        get; set;
    }
    public int Attempt
    {
        get; set;
    }
    public string FileKey { get; set; } = "";
}
