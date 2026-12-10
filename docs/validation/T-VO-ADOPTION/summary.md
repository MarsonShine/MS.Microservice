# 多属性值对象接入复查

2026-12-10 检查仓库中的构造器、工厂及现有校验入口，选择能保留调用时序和发布边界的两组状态。

| 既有类型或入口 | 联合约束与处理 |
| --- | --- |
| Reference 的 UserProfile、ProfileAuditEntry | Issuer 与 Subject 各有字符上限，组合还受 2,000 字节 UTF-8 上限约束。内部 ProfileExternalIdentity 统一校验。外部验证入口直接复用规则，聚合与审计构造消费已校验的值。 |
| LabSearchCatalog 的文档版本 | 文档版本要求规范文件键和非空来源，删除墓碑要求两者均为空。CatalogRevisionSource 验证组合并交给持久化写入，仍使用原字段和异常。文档版本为文件撤回预留的上限规则继续在目录入口验证。 |
| CachePolicy、VideoWatermarkOptions、SearchRequest | 分别约束本地 TTL 与总 TTL、水印起止、查询日期或匹配模式。公开构造器、init 或查询时校验有现存调用依赖，且共享模块导出工具拒绝显式引用 build 下的项目。 |
| SMTP 配置、音频淡入淡出、SearchChange | SMTP 的认证字段依赖 TLS 且由绑定后的发送器校验；音频长度约束依赖输入解码结果；SearchChange 包含 SearchDocument 及公开 record 契约。 |

两个新增值对象均为内部类型。Reference 的公开入参、错误消息、原始字符串与 SQLite 字段保持原有语义。Lab 保留异常类型、参数名、校验顺序、同版本冲突与撤回语义，EF 模型和 DDL 沿用原定义。创建档案、审计条目和目录版本时会多构造一个短生命周期值对象，公开的纯身份校验入口无需分配该对象。

[外部身份实现](../../../samples/Reference/MS.Microservice.Reference.Domain/ProfileExternalIdentity.cs) · [版本来源实现](../../../samples/Lab/MS.Microservice.Lab.Persistence/Tools/CatalogRevisionSource.cs)

## 验收结果

- 实现前，用新增用例验证旧行为。Reference.Domain 的 UserProfileTests 10 项通过，Lab 的来源组合边界 1 项通过。
- `dotnet restore MS.Microservice.slnx --configfile nuget.config` 成功。`dotnet build MS.Microservice.slnx --no-restore -c Release -m:4` 通过，0 警告、0 错误。
- 用 `dotnet test <项目> -c Release --no-build --no-restore` 运行 Reference.Domain（22）、Reference.Application（11）、Reference.Persistence（6）、Reference.Web（79）和 ValueObjects（6）。Lab 使用 LabSearchProjectionTests、TaskSearchCatalogApiTests 和 TaskSearchToolsApiTests 过滤（5），Architecture 使用 ComponentBoundaryTests 过滤（13）。合计 142 项通过，0 失败、0 跳过。
- `pwsh -NoProfile -File build/validate-build-layout.ps1` 检查 Docker 还原依赖图的 18 个项目。Reference.Web 与 Lab 的 Release 输出目录和主程序 deps.json 均无生成器运行时依赖。
