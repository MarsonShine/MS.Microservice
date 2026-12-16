using Microsoft.AspNetCore.Http;
using MS.Microservice.Core.Identity;
using SqlSugar;

namespace MS.Microservice.Persistence.SqlSugar.Advance.Sharding;

internal sealed class UserSpecificSqlSugarClientProvider(
    IHttpContextAccessor httpContextAccessor,
    IUserHashSplitSqlSugarClientFactory clientFactory) : IUserSpecificSqlSugarClientProvider
{
    public ISqlSugarClient Client
    {
        get
        {
            var identity = httpContextAccessor.HttpContext?.User.Identities.FirstOrDefault(i => i.IsAuthenticated);
            if (!int.TryParse(identity?.FindFirst(JwtClaimTypes.Id)?.Value, out var userId) || userId <= 0)
            {
                throw new UnauthorizedAccessException("当前请求缺少有效的用户身份。");
            }

            return clientFactory.GetSqlSugarClient(userId);
        }
    }
}
