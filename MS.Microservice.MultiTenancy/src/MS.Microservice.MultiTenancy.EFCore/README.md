# EF Core 的共享表隔离

让业务上下文继承 `TenantDbContext`，在构造函数中传入 `DbContextOptions` 和当前 `TenantScope`。受保护实体实现 `ITenantRow`。先配置带租户标识的复合主键和已有业务查询过滤器，再对实体调用 `ProtectTenantRows`。

```csharp
protected override void OnModelCreating(ModelBuilder model)
{
    var note = model.Entity<Note>();
    note.HasKey(row => new { row.TenantId, row.Id });
    ProtectTenantRows(note);
}
```

将新增实体的 `TenantId` 留为 `null`，值生成器会填入当前租户。脱离跟踪的更新和删除需要携带已授权租户的完整键。跨实体关联和租户内唯一索引也要包含租户字段。仅向普通调用方公开受限的仓储接口，原始 SQL、忽略全局过滤器及批量写入须独立限定租户。
