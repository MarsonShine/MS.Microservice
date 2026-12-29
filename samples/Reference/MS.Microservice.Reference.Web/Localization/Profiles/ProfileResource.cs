using MS.Microservice.Reference.Application;

namespace MS.Microservice.Reference.Web.Localization.Profiles;

internal sealed class ProfileResource
{
    internal const string WriteConflict = nameof(WriteConflict);

    internal static string? KeyFor(string? reason) => reason switch
    {
        ProfileErrors.AlreadyExistsReason => "AlreadyExists",
        ProfileErrors.VersionConflictReason => "VersionConflict",
        _ => null
    };
}
