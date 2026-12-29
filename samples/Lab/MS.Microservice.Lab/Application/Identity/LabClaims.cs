using System.Globalization;
using System.Security.Claims;
using MS.Microservice.Core.Identity;

namespace MS.Microservice.Lab.Application.Identity;

internal static class LabClaims
{
    internal const string TokenVersion = "token_version";

    private static Claim? SingleClaim(ClaimsPrincipal principal, string type)
    {
        using var claims = principal.FindAll(type).GetEnumerator();
        if (!claims.MoveNext())
        {
            return null;
        }

        var first = claims.Current;
        return claims.MoveNext() ? null : first;
    }

    internal static bool TryGetTokenVersion(ClaimsPrincipal principal, out long version)
        => long.TryParse(SingleClaim(principal, TokenVersion)?.Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out version);

    internal static bool TryGetUserId(ClaimsPrincipal principal, out int userId)
    {
        userId = 0;
        return principal.Identity?.IsAuthenticated == true &&
            int.TryParse(SingleClaim(principal, JwtClaimTypes.Id)?.Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out userId) && userId > 0;
    }

    internal static bool TryBindSubject(ClaimsPrincipal principal, int userId)
    {
        if (principal.Identity is not ClaimsIdentity identity || SingleClaim(principal, "sub") is not { } subject ||
            subject.Value != userId.ToString(CultureInfo.InvariantCulture))
        {
            return false;
        }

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

    internal static bool TryGetRoleIds(ClaimsPrincipal principal, string claimType, out int[] roleIds)
    {
        var ids = new HashSet<int>();
        foreach (var claim in principal.FindAll(claimType))
        {
            foreach (var value in claim.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var roleId) || roleId <= 0)
                {
                    roleIds = [];
                    return false;
                }

                ids.Add(roleId);
            }
        }

        roleIds = [.. ids];
        return roleIds.Length > 0;
    }
}
