using MS.Microservice.Reference.Application;
using MS.Microservice.Reference.Domain;

namespace MS.Microservice.Reference.Web.Localization.Profiles;

internal sealed class ProfileResource
{
    internal const string WriteConflict = nameof(WriteConflict);

    internal static string? KeyFor(string? reason) => reason switch
    {
        ProfileErrors.AlreadyExistsReason => "AlreadyExists",
        ProfileErrors.VersionConflictReason => "VersionConflict",
        ProfileErrors.ExpectedVersionReason => "ExpectedVersion",
        ProfileErrors.NotFoundReason => "NotFound",
        ProfileValidationException.Identity => "Identity",
        ProfileValidationException.DisplayName => "DisplayName",
        ProfileValidationException.RolesAndTime => "RolesAndTime",
        ProfileValidationException.UnknownRole => "UnknownRole",
        _ => null
    };
}
