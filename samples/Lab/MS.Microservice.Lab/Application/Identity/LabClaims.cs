using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Claims;
using MS.Microservice.Core.Identity;

namespace MS.Microservice.Lab.Application.Identity;

internal static class LabClaims
{
    internal static bool TryGetUserId(ClaimsPrincipal principal, out int userId)
    {
        userId = 0;
        var ids = principal.FindAll(JwtClaimTypes.Id).Take(2).ToArray();
        return principal.Identity?.IsAuthenticated == true && ids.Length == 1 &&
            int.TryParse(ids[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out userId) && userId > 0;
    }

    internal static bool HasMatchingSubject(ClaimsPrincipal principal, int userId)
    {
        var subjects = principal.FindAll("sub").Take(2).ToArray();
        return subjects.Length == 1 && subjects[0].Value == userId.ToString(CultureInfo.InvariantCulture);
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
