using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Claims;
using MS.Microservice.Core.Identity;

namespace MS.Microservice.Lab.Application.Identity;

internal static class LabClaims
{
    internal const string TokenVersion = "token_version";

    internal static bool TryGetTokenVersion(ClaimsPrincipal principal, out long version)
    {
        version = 0;
        var versions = principal.FindAll(TokenVersion).Take(2).ToArray();
        return versions.Length == 1 &&
            long.TryParse(versions[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out version);
    }

    internal static bool TryGetUserId(ClaimsPrincipal principal, out int userId)
    {
        userId = 0;
        var ids = principal.FindAll(JwtClaimTypes.Id).Take(2).ToArray();
        return principal.Identity?.IsAuthenticated == true && ids.Length == 1 &&
            int.TryParse(ids[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out userId) && userId > 0;
    }

    internal static bool TryBindSubject(ClaimsPrincipal principal, int userId)
    {
        var subjects = principal.FindAll("sub").Take(2).ToArray();
        if (principal.Identity is not ClaimsIdentity identity || subjects.Length != 1 ||
            subjects[0].Value != userId.ToString(CultureInfo.InvariantCulture))
        {
            return false;
        }

        var subject = subjects[0];
        var identifiers = principal.FindAll(ClaimTypes.NameIdentifier).Take(2).ToArray();
        if (identifiers.Length > 0)
        {
            return identifiers.Length == 1 && identifiers[0].Value == subject.Value &&
                identifiers[0].Issuer == subject.Issuer;
        }

        // 关闭自动映射后，工具和审计仍按 NameIdentifier 确定归属。租户校验还需要原签发者。
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, subject.Value, subject.ValueType, subject.Issuer));
        return true;
    }

    internal static bool TryGetClaimedRoleIds(
        ClaimsPrincipal principal,
        string claimType,
        [NotNullWhen(true)] out HashSet<int>? roleIds)
    {
        roleIds = [];
        var claims = principal.FindAll(claimType).ToArray();
        if (claims.Length == 0)
        {
            return false;
        }

        foreach (var value in claims.SelectMany(claim => claim.Value.Split(
            ';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (!int.TryParse(value, out var roleId) || roleId <= 0)
            {
                roleIds = null;
                return false;
            }

            roleIds.Add(roleId);
        }

        if (roleIds.Count == 0)
        {
            roleIds = null;
            return false;
        }

        return true;
    }
}
