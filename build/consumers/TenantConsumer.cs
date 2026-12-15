using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MS.Microservice.MultiTenancy.Abstractions;
using MS.Microservice.MultiTenancy.AspNetCore;
using MS.Microservice.MultiTenancy.EFCore;

internal static class TenantConsumer
{
    public static async Task VerifyAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var services = new ServiceCollection()
            .AddTenantResolution(directory =>
            {
                directory.SubjectIssuer = ClaimsIdentity.DefaultIssuer;
                directory.Members.Add("a", ["reader"]);
                directory.Members.Add("b", ["reader"]);
            })
            .AddDbContext<Notes>(options => options.UseSqlite(connection))
            .BuildServiceProvider();
        foreach (var tenant in new[] { "a", "b" })
        {
            await using var scope = services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "reader")], "consumer"));
            http.Request.Headers["X-Tenant-Id"] = tenant;
            http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new TenantRequired()), "consumer"));
            var called = false;
            await new TenantMiddleware(async context =>
            {
                var db = context.RequestServices.GetRequiredService<Notes>();
                await db.Database.EnsureCreatedAsync();
                db.Add(new Note { Id = 1 });
                await db.SaveChangesAsync();
                if ((await db.Set<Note>().AsNoTracking().SingleAsync()).TenantId != tenant)
                {
                    throw new InvalidOperationException("Consumer read a note owned by another tenant.");
                }
                called = true;
            }).InvokeAsync(http, services.GetRequiredService<TenantDirectory>());
            if (!called)
            {
                throw new InvalidOperationException("The authorized consumer endpoint was not reached.");
            }
        }
    }

    private sealed class Note : ITenantRow
    {
        public string TenantId { get; set; } = null!;
        public int Id
        {
            get; set;
        }
    }

    private sealed class Notes(DbContextOptions<Notes> options, TenantScope tenant) : TenantDbContext(options, tenant)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            var notes = builder.Entity<Note>();
            notes.HasKey(note => new { note.TenantId, note.Id });
            ProtectTenantRows(notes);
        }
    }
}
