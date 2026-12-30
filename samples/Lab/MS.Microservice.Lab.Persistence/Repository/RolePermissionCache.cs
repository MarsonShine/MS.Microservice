using System.Collections.Frozen;
using Microsoft.Extensions.Caching.Memory;
using MS.Microservice.Domain.Consts;

namespace MS.Microservice.Persistence.EFCore.Repository;

// 只共享角色的权限码。版本随授权配置一起提交，过期时间和容量只负责回收内存。
internal sealed class RolePermissionCache : IDisposable
{
    private readonly MemoryCache _entries = new(new MemoryCacheOptions
    {
        SizeLimit = 4096
    });

    internal FrozenSet<string>? Get(Guid revision, int roleId)
        => _entries.Get<FrozenSet<string>>((revision, roleId));

    internal FrozenSet<string> Store(Guid revision, int roleId, IEnumerable<string> paths)
    {
        var permissions = paths.Where(LabPermissions.Registered.Contains).ToFrozenSet(StringComparer.Ordinal);
        _entries.Set((revision, roleId), permissions, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10)
        });
        return permissions;
    }

    public void Dispose() => _entries.Dispose();
}
