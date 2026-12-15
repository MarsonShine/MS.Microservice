using System.Diagnostics.CodeAnalysis;

namespace MS.Microservice.Reference.Domain;

public sealed class ProfileAuditEntry
{
    public Guid MessageId
    {
        get; private set;
    }
    public string Consumer { get; private set; } = "";
    public Guid ProfileId
    {
        get; private set;
    }
    public int ProfileVersion
    {
        get; private set;
    }
    public string Action { get; private set; } = "";
    public string ActorIssuer { get; private set; } = "";
    public string ActorSubject { get; private set; } = "";
    public DateTimeOffset OccurredAtUtc
    {
        get; private set;
    }
    private ProfileAuditEntry()
    {
    }

    public ProfileAuditEntry(Guid messageId, string consumer, Guid profileId, int version,
        [StringSyntax("MS.Choice", ProfileActions.Created, ProfileActions.Updated)] string action,
        string actorIssuer, string actorSubject, DateTimeOffset occurredAtUtc)
    {
        var actor = ProfileExternalIdentity.Require(actorIssuer, actorSubject);
        if (messageId == Guid.Empty || profileId == Guid.Empty || version < 1 || string.IsNullOrWhiteSpace(consumer)
            || action is not (ProfileActions.Created or ProfileActions.Updated) || occurredAtUtc == default || occurredAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ProfileValidationException("Invalid profile audit event.");
        }
        (MessageId, Consumer, ProfileId, ProfileVersion, Action, ActorIssuer, ActorSubject, OccurredAtUtc)
            = (messageId, consumer, profileId, version, action, actor.Issuer, actor.Subject, occurredAtUtc);
    }
}
