# Lab 审计明细的 DTO 映射

2026-12-09，在基线 `e1ed483` 上使用 .NET SDK 11.0.101、Release 配置和 Riok.Mapperly 4.3.1 验证。

订单审计与敏感数据审计两个查询共用 `AuditDemoRecordMapper`。查询完成后，Mapperly 生成的代码复制同名字段；映射中明确指定了两种转换。数据库里的 UTC ticks 按零时差构造 `DateTimeOffset`，变更明细 JSON 解析为 `JsonElement`，作为 JSON 数组返回。筛选、排序、数量限制和用户权限由各查询处理。

| 验收 | 实测结果 |
| --- | --- |
| 两个查询的 API 测试 | 2 个通过。读取订单审批的四条明细时核对了字段、JSON 前后值、UTC 原始 ticks 与零时差。敏感数据查询验证了掩码、隐藏值和用户隔离。 |
| 增加未映射的目标属性 | 在 `AuditDemoRecord` 临时添加 `public string? ReviewOnlyCode { get; init; }` 后构建 Lab。编译器在映射声明处报错 `RMG012`，明确指出目标的 `ReviewOnlyCode` 在源类型 `AuditRecord` 上找不到。 |
| 恢复 DTO 后构建 | Lab 构建通过，0 个警告、0 个错误。 |

复查命令：

```powershell
dotnet restore test/MS.Microservice.Lab.Tests/MS.Microservice.Lab.Tests.csproj --configfile nuget.config
dotnet test test/MS.Microservice.Lab.Tests/MS.Microservice.Lab.Tests.csproj --no-restore -c Release --filter 'FullyQualifiedName~AuditToolsApiTests|FullyQualifiedName~SensitiveDataToolsApiTests'
dotnet build samples/Lab/MS.Microservice.Lab/MS.Microservice.Lab.csproj --no-restore -c Release
```
