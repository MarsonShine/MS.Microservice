using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MS.Microservice.Caching;
using MS.Microservice.Lab.Persistence.Tools;
using MS.Microservice.MultiTenancy.Abstractions;
using MS.Microservice.MultiTenancy.AspNetCore;

namespace MS.Microservice.Lab.Infrastructure.Labs;

public static class TenantNotesLab
{
    public static bool Add(WebApplicationBuilder builder, bool lab)
    {
        var config = builder.Configuration.GetSection("MultiTenancy");
        if (!lab || !config.GetValue<bool>("Enabled"))
        {
            return false;
        }
        var path = config["Database"];
        if (path is null || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException("MultiTenancy:Database must be an absolute SQLite file path.");
        }
        builder.Services.AddTenantResolution(directory => config.Bind(directory));
        builder.Services.AddScoped(services => new TenantNotes(path, services.GetRequiredService<TenantScope>()));
        return true;
    }

    public static void Map(WebApplication app)
    {
        var group = app.MapGroup("/lab/tenant-notes").WithMetadata(new TenantRequired()).RequireAuthorization();
        group.MapGet("/{id}", ReadAsync);
        group.MapPut("/{id}", WriteAsync);
        group.MapDelete("/{id}", DeleteAsync);
    }

    private static async Task<IResult> ReadAsync(string id, TenantNotes notes, TenantScope tenant, ClaimsPrincipal user,
        IGovernedCache cache, TenantJobRunner jobs, CancellationToken token)
    {
        var revision = await notes.RevisionAsync(id, token);
        if (revision is null)
        {
            return Results.NotFound();
        }

        // A new revision invalidates every user's view of this note, including readers in other processes.
        var subject = user.Identities.First(identity => identity.IsAuthenticated).FindFirst(ClaimTypes.NameIdentifier)!.Value;
        var cacheScope = tenant.CacheScope(subject);
        var tenantId = tenant.TenantId;
        var key = cache.CreateKey<NoteContent?>("tenant-note-v1", cacheScope, revision.Value.ToString("N"));
        var note = await cache.GetOrCreateAsync(key, async cancellation => await jobs.RunAsync(tenantId,
            (services, loadToken) => services.GetRequiredService<TenantNotes>().ReadAsync(id, revision.Value, loadToken), cancellation), token);
        return note is null ? Results.NotFound() : Results.Ok(note);
    }

    private static async Task<IResult> WriteAsync(string id, NoteContent content, TenantNotes notes, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(content.Text))
        {
            return Results.BadRequest();
        }
        try
        {
            await notes.WriteAsync(id, content, token);
            return Results.NoContent();
        }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> DeleteAsync(string id, TenantNotes notes, CancellationToken token)
    {
        try
        {
            return await notes.DeleteAsync(id, token) ? Results.NoContent() : Results.NotFound();
        }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
        {
            return Results.Conflict();
        }
    }
}
