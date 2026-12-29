extern alias core;

using MS.Microservice.Reference.Web.Localization.Requests;
using Microsoft.Extensions.Localization;
using MS.Microservice.AspNetCore;
using MS.Microservice.Localization.AspNetCore;
using MS.Microservice.Reference.Web.Localization.Profiles;
using core::MS.Microservice.Core.Functional;
using MS.Microservice.Messaging;
using MS.Microservice.Reference.Application;
using MS.Microservice.Reference.Domain;
using MS.Microservice.Reference.Web.HttpIdempotency;

namespace MS.Microservice.Reference.Web;

internal static class ProfileEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var profiles = app.MapGroup("/profiles").RequireAuthorization("Manage");
        profiles.MapPost("", async (CreateProfile request, ProfileService service, HttpContext http,
            ExternalIdentityOptions identity, IStringLocalizer<ProfileResource> resources, CancellationToken token) =>
            Respond(await service.CreateWithReasonAsync(request, ReferenceActor.From(http.User, identity), token), resources,
                profile => Results.Created($"/api/v1/profiles/{profile.Id}", profile)))
            .RequireHttpIdempotency("profiles.create");
        profiles.MapGet("", async (IProfileRepository repository, CancellationToken token,
            [QueryRange(0, int.MaxValue)] int skip = 0, [QueryRange(1, 200)] int take = 50) =>
            Results.Ok((await repository.ListAsync(skip, take, token)).Select(ProfileView.From)));
        profiles.MapGet("/{id:guid}", async (Guid id, IProfileRepository repository, CancellationToken token) =>
            await repository.GetAsync(id, token) is { } profile ? Results.Ok(ProfileView.From(profile)) : Results.NotFound());
        profiles.MapPatch("/{id:guid}", async (Guid id, ChangeProfile request, ProfileService service, HttpContext http,
            ExternalIdentityOptions identity, IStringLocalizer<ProfileResource> resources, CancellationToken token) =>
            Respond(await service.ChangeWithReasonAsync(id, request, ReferenceActor.From(http.User, identity), token),
                resources, Results.Ok));
        app.MapGet("/roles", () => Results.Ok(ProfileRoles.All)).RequireAuthorization("Manage");
        app.MapGet("/me", async (HttpContext http, ExternalIdentityOptions identity,
            IProfileRepository repository, CancellationToken token) =>
        {
            var actor = ReferenceActor.From(http.User, identity);
            var profile = await repository.FindAsync(actor.Issuer, actor.Subject, token);
            return profile is null ? Results.NotFound() : Results.Ok(ProfileView.From(profile));
        }).RequireAuthorization();
        app.MapGet("/audit", async (IProfileAuditRepository repository, CancellationToken token,
            Guid? profileId = null, [QueryRange(1, 200)] int take = 50) =>
            Results.Ok(await repository.ListAsync(profileId, take, token))).RequireAuthorization("Manage");
    }

    public static void MapOperations(IEndpointRouteBuilder app)
    {
        var operations = app.MapGroup("/api/operations/messages").RequireAuthorization("MessagingOperations");
        operations.MapGet("/failures", async (IFailedMessageOperations failures, CancellationToken token,
            [QueryRange(1, 1000)] int limit = 100) => Results.Ok(await failures.ListAsync(limit, token)));
        operations.MapPost("/failures/{failureId}/replay", async (string failureId, IFailedMessageOperations failures, CancellationToken token) =>
            await failures.ReplayAsync(failureId, token) switch
            {
                ReplayResult.Accepted => Results.Accepted(),
                ReplayResult.NotFound => Results.NotFound(),
                _ => Results.Conflict(new { code = "invalid_replay_state" })
            });
    }

    private static IResult Respond<T>(Either<ReferenceError, T> result, IStringLocalizer<ProfileResource> resources,
        Func<T, IResult> success)
        => result.Match(failure => LocalizedErrorResults.ToProblem(failure.Error, resources,
            ProfileResource.KeyFor(failure.Reason), failure.Arguments), success);
}
