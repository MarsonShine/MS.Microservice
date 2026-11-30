# Search 批量输入规范化验收

2026-11-30 在 Windows、.NET SDK 11.0.100 上验证，基线为 `8db6445`。覆盖公开入口 `ApplyBatch`、`Publish`、`Search` 及同一实例的后续重试。[实现与写入时序图](../../../src/MS.Microservice.Search/docs/search-design.md#整批规范化与首次写入)

| 阶段 | 命令 | 结果 |
| --- | --- | --- |
| 基线代码加新回归用例 | `dotnet test test/MS.Microservice.Search.Tests -c Release --filter FullyQualifiedName~NormalizationFailureInLaterEntryPreservesOnlyEarlierSuccessfulBatches -p:NuGetAudit=false --verbosity quiet` | 3 项失败，0 项通过 |
| 修复后完整模块 | `dotnet test test/MS.Microservice.Search.Tests -c Release --no-restore --verbosity minimal` | 10 项通过，0 项失败，0 项跳过 |

先缓冲一份名为 `report.txt` 的文档，再提交一批两项。第二项的文件名、路径或正文分别含 `U+FFFE`。旧代码抛出 `ArgumentException`，随后发布时，失败批次的第一项与最先缓冲的文档同时可查。修复后三种输入均保留最先缓冲的文档，再提交失败批次的第一项会计为首次写入。[回归用例](../../../test/MS.Microservice.Search.Tests/DocumentSearchIndexTests.cs)

完整模块还校验了既有长正文指纹、重启后重放、版本冲突、墓碑、快照、并发查询和分页。Markdown 在本地转为 HTML 后经 Edge 渲染，核对了图中六个步骤、连接方向和发布结果。本次验证覆盖参数拒绝的边界，未注入磁盘故障或测量规范化文本的峰值内存。
