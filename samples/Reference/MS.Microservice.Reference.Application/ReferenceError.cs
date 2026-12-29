using MS.Microservice.Core.Functional;

namespace MS.Microservice.Reference.Application;

/// <summary>保留原始错误和业务原因，供展示层选择文案。</summary>
public sealed record ReferenceError(Error Error, string? Reason = null)
{
    /// <summary>提供公开文案所需的格式参数，例如规则允许的最大长度。</summary>
    public object[] Arguments { get; init; } = [];
}

public static class ProfileErrors
{
    public const string AlreadyExistsReason = "profile.already_exists";
    public const string VersionConflictReason = "profile.version_conflict";

    internal static ReferenceError AlreadyExists()
        => new(Error.Conflict("A profile already exists for this external identity."), AlreadyExistsReason);

    internal static ReferenceError VersionConflict()
        => new(Error.Conflict("Profile changed; reload its current version."), VersionConflictReason);
}
