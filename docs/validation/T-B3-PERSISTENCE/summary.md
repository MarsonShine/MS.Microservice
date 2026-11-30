# EF Core 局部更新的审计原值验收

2026-11-30 在 Windows、.NET SDK 11.0.100 和 SQLite 内存数据库上验证。基线为 `a4f8c8a`。测试使用两个连续的公开 `SaveChangesAsync` 调用，分别读取业务列和已保存的审计 JSON。[代码对照和字段时序](../../../MS.Microservice.Persistence/docs/automatic-auditing.md#局部更新之后哪些字段有可信原值)

| 场景 | 修复前观测 | 修复后观测 |
| --- | --- | --- |
| 按键附加，仅写 Status，再显式清空 Phone | 库中原手机号仍在，第二次 SQL 写入 NULL，审计明细漏掉 Phone | Phone 包含 `beforeKnown:false` 和 `after:null`，Status 保留上次保存的原值 |
| 同样的局部更新，随后删除订单 | 将从未读过的 Phone 标成 `beforeKnown:true` | Phone 原值未知，Status 旧值为 Approved |
| 关闭自动检测，只保存非审计列 Code，下次显式更新 Status | 库中状态从 Pending 更新为 Approved，审计表为空 | 记录 Status 的新值，更新来源未知时省略 before |
| 相同手动更新，首次保存时关闭审计，第二次重新启用 | 仅修复审计保存路径时，该变体仍漏记 | 未采集字段的手动保存后清除该实体原值标记，下一次可记录实际写入 |

基线分别运行 `PartialAttachedSaveEstablishesOriginalsOnlyForWrittenFields` 和 `UnmarkedChangeAcceptedDuringAnotherUpdateCannotBecomeADatabaseOriginal` 的定向测试，前者两例失败，后者在审计开启时一例失败。加入关闭审计的变体后，在只处理审计保存的中间版本再次验证，开启分支通过、关闭分支失败。[SQLite 回归用例](../../../MS.Microservice.Persistence/test/MS.Microservice.Persistence.EFCore.Tests/AutomaticAuditingTests.cs)

```powershell
dotnet test MS.Microservice.Persistence/MS.Microservice.Persistence.slnx -c Release --no-restore --verbosity minimal
```

最终完整方案通过 46 项（EFCore 26 项、SqlSugar 20 项），失败和跳过均为 0。已有用例覆盖同步保存、外层事务回滚、失败重试、敏感值保护、预算和已查询实体。技术文档在本地 Markdown 转 HTML 预览中核对了字段、箭头和 JSON 标签。本次未执行 PostgreSQL 性能或多会话并发测试。
