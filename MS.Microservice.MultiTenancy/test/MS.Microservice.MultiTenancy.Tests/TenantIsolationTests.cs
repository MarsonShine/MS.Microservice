using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.MultiTenancy.Abstractions;
using MS.Microservice.MultiTenancy.EFCore;
using Xunit;

namespace MS.Microservice.MultiTenancy.Tests;

public sealed class TenantIsolationTests
{
    [Fact]
    public async Task CompositeKeysConstrainReadsDetachedWritesAndRelations()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Notes>().UseSqlite(connection).Options;
        var a = new TenantScope();
        var b = new TenantScope();
        using var leaseA = a.Open("a");
        using var leaseB = b.Open("b");
        Assert.NotEqual(a.CacheScope("user"), b.CacheScope("user"));
        Assert.NotEqual(a.CacheScope("user"), a.CacheScope("another"));
        await using var first = new Notes(options, a);
        await first.Database.EnsureCreatedAsync();
        first.Add(new Row { Id = 1, Text = "first" });
        first.Add(new Row { Id = 2, Text = "parent" });
        first.Add(new Row { Id = 3, Text = "hidden", Hidden = true });
        first.SaveChanges();
        await using var second = new Notes(options, b);
        second.Add(new Row { Id = 1, Text = "second" });
        await second.SaveChangesAsync();
        Assert.Equal(2, await first.Set<Row>().CountAsync());
        Assert.Equal("second", (await second.Set<Row>().AsNoTracking().SingleAsync()).Text);
        Assert.Equal("a", (await first.Set<Row>().AsNoTracking().FirstAsync()).TenantId);
        second.ChangeTracker.Clear();
        second.Update(new Row { TenantId = "b", Id = 1, Text = "changed" });
        second.SaveChanges();
        second.ChangeTracker.Clear();
        second.Remove(new Row { TenantId = "a", Id = 1 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.SaveChangesAsync());
        second.ChangeTracker.Clear();
        second.Add(new Row { TenantId = "a", Id = 4 });
        Assert.Throws<InvalidOperationException>(() => second.SaveChanges());
        second.ChangeTracker.Clear();
        second.Update(new Row { TenantId = "b", Id = 2 });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        second.ChangeTracker.Clear();
        second.Add(new Row { Id = 4, ParentId = 2 });
        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
        second.ChangeTracker.Clear();
        var tracked = await second.Set<Row>().SingleAsync();
        tracked.TenantId = "a";
        Assert.Throws<InvalidOperationException>(() => second.SaveChanges());
        second.ChangeTracker.Clear();
        second.Remove(new Row { TenantId = "b", Id = 1 });
        await second.SaveChangesAsync();
        Assert.Equal("first", (await first.Set<Row>().AsNoTracking().SingleAsync(row => row.Id == 1)).Text);
    }

    private sealed class Row : ITenantRow
    {
        public string TenantId { get; set; } = null!;
        public int Id
        {
            get; set;
        }
        public int? ParentId
        {
            get; set;
        }
        public string Text { get; set; } = "";
        public bool Hidden
        {
            get; set;
        }
    }

    private sealed class Notes(DbContextOptions<Notes> options, TenantScope tenant) : TenantDbContext(options, tenant)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            var row = model.Entity<Row>();
            row.HasKey(entity => new { entity.TenantId, entity.Id });
            row.HasOne<Row>().WithMany().HasForeignKey(entity => new { entity.TenantId, entity.ParentId });
            row.HasQueryFilter(entity => !entity.Hidden);
            ProtectTenantRows(row);
        }
    }
}
