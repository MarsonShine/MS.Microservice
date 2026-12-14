# 多租户

两个团队都可以保存编号为 `draft` 的笔记。Lab 用一张 SQLite 表存放它们，读取、修改和删除都以当前已授权团队和笔记编号共同定位记录。实验默认关闭。

## 在 Lab 写入第一条笔记

从仓库根目录显式创建实验库。使用专用的绝对路径，重跑命令会保留已有笔记和租户归属。

```powershell
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -- --context tenant-notes --database E:/lab/tenant-notes.db
```

在 Lab 启动配置中加入以下设置。`SubjectIssuer` 填实际签发访问令牌的发行方，`Members` 中的值填该发行方为已登录用户签发的 `NameIdentifier`。示例中的 `user-17` 需要换成你的主体标识。沿用 Lab 已有的登录和授权配置。

```json
{
  "MultiTenancy": {
    "Enabled": true,
    "Database": "E:/lab/tenant-notes.db",
    "SubjectIssuer": "http://localhost:5210",
    "Members": { "north": ["user-17"], "south": ["user-23"] },
    "TraceTenantId": false
  }
}
```

用已有 Lab 令牌向 `PUT /lab/tenant-notes/draft` 发送 JSON，同时带上 `Authorization: Bearer <token>` 和 `X-Tenant-Id: north`。第一次写入和随后覆盖均返回 204。用相同请求头访问 `GET /lab/tenant-notes/draft` 可读回正文，`DELETE` 成功后同一 URL 返回 404。

```json
{ "text": "核对下周交付物", "parentId": null }
```

| 请求情况 | 结果 |
|---|---|
| 也可用 `?tenant=north` 选择租户 | 与请求头一致时继续 |
| 选择值重复，或请求头与查询参数冲突 | 400 |
| 未认证 | 401 |
| 缺少选择，租户未知，或主体、发行方与成员目录不匹配 | 403 |
| 父笔记在当前租户不存在，或要删除的笔记还有子笔记 | 409 |

## 在自己的宿主接入

ASP.NET Core 适配器从宿主提供的可信目录授权。EF Core 适配器把租户条件放入数据库读写。应用自行定义租户业务键、关联、表迁移和成员来源，并限制普通仓储暴露的查询入口。[ASP.NET Core 接入](src/MS.Microservice.MultiTenancy.AspNetCore/README.md) · [EF Core 建模](src/MS.Microservice.MultiTenancy.EFCore/README.md) · [作用域契约](src/MS.Microservice.MultiTenancy.Abstractions/README.md)

租户目录、缓存和数据库各自承担的约束见[共享表隔离设计](docs/shared-table-isolation.md)。[Lab 宿主](../samples/Lab/MS.Microservice.Lab/README.md)提供登录与本地运行说明。
