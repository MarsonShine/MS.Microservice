using MS.Microservice.Core.Functional;
using MS.Microservice.Messaging;
using MS.Microservice.Reference.Domain;
using static MS.Microservice.Core.Functional.F;

namespace MS.Microservice.Reference.Application;

public sealed class ProfileService(IProfileRepository profiles, IUnitOfWork unit,
    IIntegrationEventPublisher publisher, TimeProvider clock)
{
    public Task<Either<Error, ProfileView>> CreateAsync(CreateProfile request, AuditActor actor,
        CancellationToken cancellationToken = default)
        => CreateWithReasonAsync(request, actor, cancellationToken).MapLeft(failure => failure.Error);

    /// <summary>创建用户资料，失败时保留供调用方区分冲突原因的业务标识。</summary>
    public async Task<Either<ReferenceError, ProfileView>> CreateWithReasonAsync(CreateProfile request, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        try
        {
            UserProfile.ValidateIdentity(actor.Issuer, actor.Subject);
            var profile = UserProfile.Create(request.Issuer, request.Subject, request.DisplayName, request.Roles, clock.GetUtcNow());
            var result = await unit.ExecuteAsync<Outcome<ProfileView>>(async token =>
            {
                if (await profiles.FindAsync(profile.Issuer, profile.Subject, token) is not null)
                {
                    return ProfileErrors.AlreadyExists();
                }

                profiles.Add(profile);
                await EnqueueChangesAsync(profile, actor, token);
                return ProfileView.From(profile);
            }, cancellationToken);
            if (result is ProfileView)
            {
                profile.ClearDomainEvents();
            }

            return result.ToEither("A profile operation returned no result.");
        }
        catch (ProfileValidationException exception)
        {
            return Left(ProfileErrors.Validation(exception));
        }
    }

    public Task<Either<Error, ProfileView>> ChangeAsync(Guid id, ChangeProfile request, AuditActor actor,
        CancellationToken cancellationToken = default)
        => ChangeWithReasonAsync(id, request, actor, cancellationToken).MapLeft(failure => failure.Error);

    /// <summary>修改用户资料，失败时保留供调用方区分版本冲突等情况的业务标识。</summary>
    public async Task<Either<ReferenceError, ProfileView>> ChangeWithReasonAsync(Guid id, ChangeProfile request, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        if (request.ExpectedVersion < 1)
        {
            return Left(new ReferenceError(Error.Validation("ExpectedVersion must be positive."),
                ProfileErrors.ExpectedVersionReason));
        }

        UserProfile? changed = null;
        try
        {
            UserProfile.ValidateIdentity(actor.Issuer, actor.Subject);
            var result = await unit.ExecuteAsync<Outcome<ProfileView>>(async token =>
            {
                var profile = await profiles.GetAsync(id, token);
                if (profile is null)
                {
                    return new ReferenceError(Error.NotFound("Profile not found."), ProfileErrors.NotFoundReason);
                }

                if (profile.Version != request.ExpectedVersion)
                {
                    return ProfileErrors.VersionConflict();
                }

                changed = profile;
                if (profile.Change(request.DisplayName, request.Roles, clock.GetUtcNow()))
                {
                    await EnqueueChangesAsync(profile, actor, token);
                }

                return ProfileView.From(profile);
            }, cancellationToken);
            if (result is ProfileView)
            {
                changed?.ClearDomainEvents();
            }

            return result.ToEither("A profile operation returned no result.");
        }
        catch (ProfileValidationException exception)
        {
            return Left(ProfileErrors.Validation(exception));
        }
    }

    private async Task EnqueueChangesAsync(UserProfile profile, AuditActor actor, CancellationToken cancellationToken)
    {
        foreach (var change in profile.DomainEvents)
        {
            await publisher.EnqueueAsync(new UserProfileChangedV1(change.Id, change.OccurredAtUtc, change.ProfileId,
                        change.Version, change.Action, actor.Issuer, actor.Subject), cancellationToken);
        }
    }
}
