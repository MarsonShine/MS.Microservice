# ASP.NET Core 租户解析

在认证中间件后注册租户解析。将目录中的 `SubjectIssuer` 设为已经通过认证的主体声明发行方，并为每个租户给出有权选择它的主体标识。给需要租户上下文的端点添加 `TenantRequired` 元数据。

```csharp
builder.Services.AddTenantResolution(directory =>
{
    directory.SubjectIssuer = "https://issuer.example";
    directory.Members.Add("north", ["user-17"]);
});
app.UseRouting();
app.UseAuthentication();
app.UseTenantResolution();
app.UseAuthorization();
app.MapGet("/tenant", (TenantScope scope) => scope.TenantId)
    .WithMetadata(new TenantRequired()).RequireAuthorization();
```

请求可以通过 `X-Tenant-Id` 或查询参数 `tenant` 选择租户。当两个来源同时存在时，值必须一致。未知租户和未获授权的租户均返回 403。后台宿主可用 `TenantJobRunner.RunAsync` 从受信任的作业元数据建立独立作用域。作用域内通过服务提供器解析所需依赖。
