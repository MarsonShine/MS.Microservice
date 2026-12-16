using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MS.Microservice.Persistence.SqlSugar.DbContext;
using SqlSugar;
using System;

namespace MS.Microservice.Persistence.SqlSugar.Advance.Sharding
{
    public class UserHashSplitSqlSugarClientFactory(IServiceProvider serviceProvider, IOptions<ShardingOptions> options) : IUserHashSplitSqlSugarClientFactory
    {
        public ISqlSugarClient GetSqlSugarClient(long userId)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(userId);
            var count = options.Value.Count;
            if (count == 0)
            {
                throw new InvalidOperationException("ShardingOptions:ConnectionStrings must contain at least one shard.");
            }

            int shardId = (int)(userId % count);
            const string shardKey = "UserRecord";
            return serviceProvider.GetRequiredKeyedService<UserSharingDemoDbContext>($"{shardKey}{shardId}");
        }
    }
}
