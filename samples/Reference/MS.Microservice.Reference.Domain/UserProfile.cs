using System.Diagnostics.CodeAnalysis;
using MS.Microservice.Core.Domain;

namespace MS.Microservice.Reference.Domain;

public sealed class ProfileValidationException(string message) : Exception(message)
{
    public const string Identity = "profile.identity";
    public const string DisplayName = "profile.display_name";
    public const string RolesAndTime = "profile.roles_and_time";
    public const string UnknownRole = "profile.unknown_role";

    public string? Reason
    {
        get; internal init;
    }
    public object[] Arguments { get; internal init; } = [];
}

public static class ProfileActions
{
    public const string Created = "profile.created";
    public const string Updated = "profile.updated";
}

public sealed record ProfileChanged(Guid Id, Guid ProfileId, int Version,
    [StringSyntax("MS.Choice", ProfileActions.Created, ProfileActions.Updated)]
    [property: StringSyntax("MS.Choice", ProfileActions.Created, ProfileActions.Updated)] string Action,
    DateTimeOffset OccurredAtUtc);

public static class ProfileRoles
{
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[] { "reader", "editor", "administrator" });
}

public sealed class UserProfile : IAggregateRoot
{
    private readonly List<ProfileRole> _roles = [];
    private readonly List<ProfileChanged> _events = [];
    public Guid Id
    {
        get; private set;
    }
    public string Issuer { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string DisplayName { get; private set; } = "";
    public int Version
    {
        get; private set;
    }
    public DateTimeOffset UpdatedAtUtc
    {
        get; private set;
    }
    public IReadOnlyCollection<ProfileRole> Roles => _roles.AsReadOnly();
    public IReadOnlyCollection<ProfileChanged> DomainEvents => _events.AsReadOnly();
    private UserProfile()
    {
    }

    public static UserProfile Create(string issuer, string subject, string displayName, IEnumerable<string> roles,
        DateTimeOffset now)
    {
        var identity = ProfileExternalIdentity.Require(issuer, subject);
        var names = ValidateProfile(displayName, roles, now);
        var profile = new UserProfile
        {
            Id = Guid.CreateVersion7(),
            Issuer = identity.Issuer,
            Subject = identity.Subject,
            DisplayName = displayName.Trim(),
            Version = 1,
            UpdatedAtUtc = now
        };
        profile._roles.AddRange(names.Select(name => new ProfileRole(profile.Id, name)));
        profile._events.Add(new(Guid.CreateVersion7(), profile.Id, profile.Version, ProfileActions.Created, now));
        return profile;
    }

    public bool Change(string displayName, IEnumerable<string> roles, DateTimeOffset now)
    {
        var names = ValidateProfile(displayName, roles, now);
        var normalizedName = displayName.Trim();
        if (DisplayName == normalizedName && names.SequenceEqual(_roles.Select(role => role.Name).Order(StringComparer.Ordinal)))
        {
            return false;
        }

        var nextVersion = checked(Version + 1);
        DisplayName = normalizedName;
        _roles.RemoveAll(role => !names.Contains(role.Name, StringComparer.Ordinal));
        foreach (var name in names.Where(name => _roles.All(role => role.Name != name)))
        {
            _roles.Add(new(Id, name));
        }

        Version = nextVersion;
        UpdatedAtUtc = now;
        _events.Add(new(Guid.CreateVersion7(), Id, Version, ProfileActions.Updated, now));
        return true;
    }

    public void ClearDomainEvents() => _events.Clear();

    public static void ValidateIdentity(string issuer, string subject)
        => ProfileExternalIdentity.Validate(issuer, subject);

    private static string[] ValidateProfile(string displayName, IEnumerable<string> roles, DateTimeOffset now)
    {
        const int maxLength = 200;
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > maxLength)
        {
            throw new ProfileValidationException($"Display name must contain 1..{maxLength} characters.")
            {
                Reason = ProfileValidationException.DisplayName,
                Arguments = [maxLength]
            };
        }

        if (roles is null || now == default || now.Offset != TimeSpan.Zero)
        {
            throw new ProfileValidationException("Roles and a UTC change time are required.")
            {
                Reason = ProfileValidationException.RolesAndTime
            };
        }

        var names = roles.Select(role => role?.Trim().ToLowerInvariant() ?? "").Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal).ToArray();
        if (names.Any(name => !ProfileRoles.All.Contains(name, StringComparer.Ordinal)))
        {
            throw new ProfileValidationException("The profile contains an unknown business role.")
            {
                Reason = ProfileValidationException.UnknownRole
            };
        }

        return names;
    }
}

public sealed class ProfileRole
{
    public Guid ProfileId
    {
        get; private set;
    }
    public string Name { get; private set; } = "";
    private ProfileRole()
    {
    }
    internal ProfileRole(Guid profileId, string name) => (ProfileId, Name) = (profileId, name);
}
