using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.MultiTenancy.Abstractions;
using MS.Microservice.MultiTenancy.EFCore;

namespace MS.Microservice.Lab.Persistence.Tools;

internal sealed class TenantNote : ITenantRow
{
    public string TenantId { get; set; } = null!;
    public string Id { get; set; } = null!;
    public string? ParentId
    {
        get; set;
    }
    public string Text { get; set; } = "";
    public Guid Revision
    {
        get; set;
    }
}

public sealed record NoteContent(string Text, string? ParentId);

// Keep bypass APIs (DbSet, raw SQL and unrestricted specifications) out of the application's repository.
internal sealed class NotesContext(DbContextOptions<NotesContext> options, TenantScope scope) : TenantDbContext(options, scope)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        var note = builder.Entity<TenantNote>();
        note.ToTable("Notes");
        note.HasKey(row => new { row.TenantId, row.Id });
        note.HasOne<TenantNote>().WithMany().HasForeignKey(row => new { row.TenantId, row.ParentId })
            .OnDelete(DeleteBehavior.Restrict);
        ProtectTenantRows(note);
    }
}

public sealed class TenantNotes : IDisposable, IAsyncDisposable
{
    private readonly NotesContext _context;
    public TenantNotes(string path, TenantScope scope)
    {
        var options = new DbContextOptionsBuilder<NotesContext>().UseSqlite(ConnectionString(path, false)).Options;
        _context = new NotesContext(options, scope);
    }

    public Task<Guid?> RevisionAsync(string id, CancellationToken token) => _context.Set<TenantNote>()
        .Where(row => row.Id == id).Select(row => (Guid?)row.Revision).SingleOrDefaultAsync(token);

    public Task<NoteContent?> ReadAsync(string id, Guid revision, CancellationToken token) => _context.Set<TenantNote>()
        .Where(row => row.Id == id && row.Revision == revision)
        .Select(row => new NoteContent(row.Text, row.ParentId)).SingleOrDefaultAsync(token);

    public async Task WriteAsync(string id, NoteContent content, CancellationToken token)
    {
        var entity = await _context.Set<TenantNote>().SingleOrDefaultAsync(row => row.Id == id, token);
        if (entity is null)
        {
            entity = new TenantNote { Id = id };
            _context.Add(entity);
        }
        entity.Text = content.Text;
        entity.ParentId = content.ParentId;
        entity.Revision = Guid.NewGuid();
        await _context.SaveChangesAsync(token);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken token)
    {
        var entity = await _context.Set<TenantNote>().SingleOrDefaultAsync(row => row.Id == id, token);
        if (entity is null)
        {
            return false;
        }
        _context.Remove(entity);
        await _context.SaveChangesAsync(token);
        return true;
    }

    internal static string ConnectionString(string path, bool create) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
        ForeignKeys = true,
        Pooling = false
    }.ToString();

    public void Dispose() => _context.Dispose();
    public ValueTask DisposeAsync() => _context.DisposeAsync();

    public static async Task MigrateAsync(string path, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using var db = new SqliteConnection(ConnectionString(path, true));
        await db.OpenAsync(token);
        await using var transaction = db.BeginTransaction();
        await using var sql = db.CreateCommand();
        sql.Transaction = transaction;
        sql.CommandText = "PRAGMA application_id";
        var appId = (long)(await sql.ExecuteScalarAsync(token))!;
        sql.CommandText = "PRAGMA user_version";
        var version = (long)(await sql.ExecuteScalarAsync(token))!;
        const int notesAppId = 0x4D53544E;
        if (appId == notesAppId && version == 1)
        {
            return;
        }

        sql.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'";
        if (appId != 0 || version != 0 || (long)(await sql.ExecuteScalarAsync(token))! != 0)
        {
            throw new InvalidOperationException("Tenant notes require an empty database or a recognized tenant-notes database.");
        }
        sql.CommandText = $"""
            CREATE TABLE Notes (
                TenantId TEXT NOT NULL, Id TEXT NOT NULL, ParentId TEXT, Text TEXT NOT NULL, Revision TEXT NOT NULL,
                PRIMARY KEY (TenantId, Id),
                FOREIGN KEY (TenantId, ParentId) REFERENCES Notes(TenantId, Id) ON DELETE RESTRICT
            );
            CREATE INDEX IX_Notes_TenantId_ParentId ON Notes(TenantId, ParentId);
            PRAGMA application_id = {notesAppId};
            PRAGMA user_version = 1;
            """;
        await sql.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
    }
}
