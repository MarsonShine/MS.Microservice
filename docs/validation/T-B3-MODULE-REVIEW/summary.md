# 第三批模块正确性验收

2026-11-30，Windows，.NET SDK 11.0.100，基线 `a4f8c8a`。

## Caching 的空值协议

旧实现在字符串与字节数组、显式写入与工厂加载这四组新增测试中均失败。使用默认 HybridCache 的两个独立实例共用一个二级缓存，第二实例必须直接命中，测试中的回源委托一旦执行就会抛错。

`0389158` 在治理缓存的两个写入口使用同一编码，读取端还原值。测试覆盖 `null`、空值、一个零、连续两个零、零开头的非空内容以及普通值，并检查本地命中和删除后的二级缓存。新键第一次访问直接回源，历史条目按原 TTL 过期。[编码表与前后代码](../../../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/design.md#共享缓存对空字符串和空字节数组的解释)

实库验收使用临时 Redis 7.0.15，仅监听回环地址并禁用持久化。将 `MS_CACHE_REDIS_TEST_CONNECTION` 指向该实例后执行：

```powershell
dotnet test MS.Microservice.Caching/MS.Microservice.Caching.slnx -c Release --no-restore
```

Caching 13 项通过，Caching.Redis 17 项通过，失败和跳过均为 0。实库用例验证两种类型的四种空值状态可以跨实例读回，结束后 Redis 的 `DBSIZE` 为 0。[双实例回归](../../../MS.Microservice.Caching/test/MS.Microservice.Caching.Tests/SharedCacheTests.cs) · [Redis 实库用例](../../../MS.Microservice.Caching/test/MS.Microservice.Caching.Redis.Tests/RedisIntegrationTests.cs)

## 独立模块的修复与验收

| 模块 | 修复前 | 修复后与验收边界 |
| --- | --- | --- |
| AI · `2886b2b` | HTTP 200 的普通 JSON 或 SSE 携带生成错误，调用仍能正常返回；流还可能发出成功终块 | 顶层错误、首个 choice 的错误或错误结束原因都会使调用失败。流保留先前交付的片段。六个负对照均复现，AI Release 248 项通过，使用受控 HTTP 响应。[协议前后对照](../../../MS.Microservice.AI/docs/design.md#收到-http-200-后生成仍可能失败) · [模块验收](../T-B3-AI/summary.md) |
| Persistence · `fea97b7` | 只带主键的实体成功更新一列后，其他从未读取的列也可能被记为旧值已知；后续清除字段甚至会漏审 | 按实际写入的字段维护可信度。SQLite 验证了局部更新、删除及手动变更检测。EFCore 26 项、SqlSugar 20 项通过，没有测量 PostgreSQL 并发或性能。[审计原值示例](../../../MS.Microservice.Persistence/docs/automatic-auditing.md#局部更新之后哪些字段有可信原值) · [模块验收](../T-B3-PERSISTENCE/summary.md) |
| Documents · `9127612` | DOCX 同时含正文的不同兼容表示时，提取器会把选择分支和后备分支的文字或页眉引用一起纳入结果 | 只选择可理解的首个分支，否则取后备分支，跳过的内容仍受读取预算约束。4 项新增回归均在基线失败；Documents 与 Rendering 共 229 项通过、6 项 LibreOffice 用例跳过。[分支示意与前后代码](../../../MS.Microservice.Documents/src/MS.Microservice.Documents/docs/word-template-design.md#同一段文字的多个兼容版本) · [模块验收](../T-B3-DOCUMENTS/summary.md) |

## 合并后的解决方案

在 `9127612` 上保留测试用 Redis 连接，运行 `dotnet test MS.Microservice.slnx --no-restore -c Release -m:1`。49 个测试项目共 3,971 项，**3,814 通过、0 失败、157 跳过**，退出码为 0。结束后临时 Redis 键数为 0，实例已关闭。
