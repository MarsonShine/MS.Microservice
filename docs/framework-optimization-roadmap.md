# 后续工作与验证边界

当前结构与已实现职责以[总体架构](Architecture-Overview.md)、
[模块入口](../README.md)和[Lab 文档](labs/README.md)为准。
这份路线图只记录仍需处理的事项，不把未执行的验证写成完成状态。

| 未完成事项 | 现有基础 | 后续需要的证据 |
|---|---|---|
| 真实依赖故障矩阵执行 | [消息测试夹具](../MS.Microservice.Messaging/test/MS.Microservice.Messaging.IntegrationTests/README.md)已提供 | 支持的 PostgreSQL/RabbitMQ 容器环境中的执行结果与失败排查记录 |
| HTTP 幂等的真实数据库并发验证 | [EF 幂等组件](../MS.Microservice.Idempotency/README.md)、Reference 的两套迁移和带键创建端点 | 在 PostgreSQL 下同时发送相同键/相同与不同正文，核对只有一次档案与 Outbox 效果，失败请求回滚后重放原 `201`；分别验证 SelfManaged 与 Wolverine |
| 入口策略的实际容量验证 | [限流](../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/rate-limiting.md)、[请求超时](../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/request-timeouts.md)已可选接入 | 用预期并发和慢依赖检查 `429`、`504`、健康豁免及取消传播；多实例时在部署入口决定是否需要共享配额 |
| 发布与部署验收 | Reference、显式 Migrator、本地启动脚本 | 实际镜像、运行平台、配置、迁移和恢复验证；此项尚未执行 |
| 存量业务数据的 Provider 切换 | 两种具体 DbContext、独立迁移集、[独立库对照实验](labs/06-replacement.md) | 停写、备份、数据迁移、在途/死信处置及切换结果核对 |
| 可重复性能报告 | [缓存／敏感字段本地对照](components/cache-sensitive-performance.md)及各组件基准 | 继续按真实工作负载报告环境、吞吐、延迟、分配与恢复；本地微基准不替代真实后端容量验收 |
| 历史专题的可执行示例核对 | 理论与早期教程保留在 docs | 按实际使用逐篇确认路径、接口与适用版本；当前接入优先使用新入口 |
| 旧密码与 RSA 兼容路径退出 | Lab 登录时仍可验证旧 HMAC 密码；[RSA 解密](../src/MS.Microservice.Core/Security/Cryptology/rsa-oaep.md)仍读取旧密文 | 统计未升级密码记录并安排重置；确认外部 RSA 密文及调用方迁移完成，再分别删除两条只读兼容路径 |

多实例、Saga、多租户和 Kubernetes 不属于当前参考实现的完成范围。
本地构建、组件测试和源码/包消费验证通过，不能替代上述真实环境与发布验证。

旧分片路线图的文字保存在[历史快照](history/framework-optimization-roadmap-legacy.txt)。
其中旧目录、Infrastructure 门面和旧 Inbox/Outbox 状态描述不再是当前接入说明。

## EF Core 11 兼容性验证

PostgreSQL 提供程序 11.0.0 已发布。单独安排升级，将 EF Core 各包和本地 `dotnet-ef` 对齐到同一 11.x 补丁，并处理两处中央版本固定：提供程序要求 EF Core 和 Relational 均为 11.x、`Npgsql >= 11.0.0`；EF SQLite 11.0.0 要求 `SQLitePCLRaw.bundle_e_sqlite3 >= 3.0.5`，仓库当前固定为 3.0.2。[中央版本表](../Directory.Packages.props) · [PostgreSQL 提供程序](https://www.nuget.org/packages/Npgsql.EntityFrameworkCore.PostgreSQL/11.0.0#dependencies-body-tab) · [SQLite 提供程序](https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Sqlite/11.0.0#dependencies-body-tab)

Wolverine 5.31.0 在本仓库使用其 net10.0 资产，EF Core 下限为 10.0.2。升级时验证显式 DatabaseMigrator、SQLite 编译模型，以及真实 PostgreSQL/RabbitMQ 上的事务、Outbox 和崩溃恢复。Pomelo 9.0.0 只接受 EF Relational 9.0.0 至 9.0.999，当前仅在中央版本表声明；接入 MySQL 时再选兼容提供程序。[Wolverine 依赖](https://www.nuget.org/packages/WolverineFx.EntityFrameworkCore/5.31.0#dependencies-body-tab) · [Pomelo 依赖](https://www.nuget.org/packages/Pomelo.EntityFrameworkCore.MySql/9.0.0#dependencies-body-tab) · [现有 CI 验证](../.github/workflows/dotnet-ci.yml)

## 后台导入导出下一步

Lab 商品 CSV 已经能后台导入、下载错误报告和按原批次导出。接入第二种业务时，再看字段映射、事务和校验能共用多少。若需要重复执行或断点续跑，先确定同一批次的幂等规则。支持 XLSX 前要单独测工作簿峰值内存，CSV 的流式结果无法代入。 [Lab CSV 实验](../MS.Microservice.Tasks/docs/data-transfer-jobs-design.md)

## 按实际应用触发的候选能力

下面的候选项尚未实现，也没有默认接入 Reference。只有出现表中的实际需求并能准备验证环境时，才为它开新 slice；每项都应先确认现有 .NET 或部署平台能力是否足够。
新增附加能力时，宿主默认不接入，并提供明确的启用选项；关闭状态应不注册该能力专用的后台服务，也不要求其专用存储。若数据迁移或就绪检查仍依赖该能力，需要在同一 slice 说明并验证这个边界。

| 触发条件 | 可做的能力 | 现有基础与最小验收 |
| --- | --- | --- |
| 出现第二个同步调用的服务，且目标地址会随环境变化 | 服务发现适配 | 已有可选 [HTTP 韧性客户端](../src/MS.Microservice.Http.Resilience/README.md)。先用配置或部署平台的服务名连接两个测试实例；验证地址变化、一个实例失联、总超时与取消，不自建注册中心。 |
| 应用需要保存由本框架加密的数据，并要求在不停读旧数据时轮换密钥 | 密钥来源和密钥 ID | [AES-GCM v1](../src/MS.Microservice.Core/Security/Cryptology/authenticated-encryption.md) 只有格式版本，没有密钥 ID。先确定实际密钥管理服务，再设计新封套版本、旧新密钥并存期限及错误密钥测试；不能把密钥写进仓库配置。 |
| 多实例服务反复读取同一批数据，且能说明失效规则 | 共享缓存后端与失效广播验证 | [Caching](../MS.Microservice.Caching/src/MS.Microservice.Caching/README.md) 已统一键、策略、回源预算与监测，旧 Core／Lab 缓存已移除。显式 JSON 元数据入口已提供，但仍需选定真实后端，验证跨实例读取、过期、回源、主动失效、故障和所需的 AOT 发布；广播适配尚未实现。 |
| 业务文件必须跨实例访问，不能继续保存在单机目录 | 对象存储适配 | Lab 上传目前使用本地 `StorageDirectory`。先选定对象存储及权限模型，再验证大小限制、流式上传、取消、失败清理和下载授权；不把 Lab 文件接口直接升为通用 API。 |
| 部署要求 Prometheus 直接抓取宿主指标 | 可选抓取端点 | 先核对现有 OTLP Collector 是否已能对接后端。需要直抓时再接入 ASP.NET Core exporter、映射指标端点并限制访问范围，在真实采集配置中核对指标。 |
| 宿主已有 Microsoft `IChatClient` 实现，需要接入现有模型路由 | 可选聊天 Provider | 由 `IAIChatProvider` 包装注入的客户端，验证消息、流式结束、用量和取消。工具调用另需定义调用请求与结果如何回传；嵌入向量由独立的 `IEmbeddingGenerator` 提供。[现有 Provider 契约](../MS.Microservice.AI/src/MS.Microservice.AI.Abstractions/IAIChatProvider.cs) · [微软接口说明](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai) |
| 同一资源在多个实例之间出现写冲突，或可量化的重复执行成本 | 跨实例互斥 | 先确认数据库事务、唯一约束或幂等键是否已覆盖用例。需用 PostgreSQL 锁时，验证断连、重新获取及旧持有者恢复后的写入；跨资源写入须由资源端校验版本或单调递增的令牌。仅为减少重复计算时可接受偶发重复；`DistributedLock.Redis` 的互斥锁使用 Redlock，排除该算法时也应排除该实现。[锁与过期写入](How-To-Do-Distributed-Locking.md) · [Redis 实现说明](https://github.com/madelson/DistributedLock/blob/master/docs/DistributedLock.Redis.md#implementation-notes) |
| 本地联调需要同时拉起三个以上依赖服务，或新环境准备耗时成为明确问题 | 本地开发编排 | 已有 [start-local.ps1](../build/start-local.ps1) 和各模块的 Testcontainers 夹具。先确认 Aspire 当前版本支持 .NET 11，再用 AppHost 编排 PostgreSQL、RabbitMQ 和 Keycloak，验证一条命令启动 Reference 或 Lab；CI 与发布流程保持不变。 |
| 业务需要按语义相似度检索文档，关键词检索不能满足 | 可选嵌入向量与向量检索 | [Search](../src/MS.Microservice.Search/README.md) 目前是文件名、路径和正文的关键词索引。先确定嵌入模型和向量存储（优先 PostgreSQL 的 pgvector），再验证写入、近邻查询、索引重建与删除版本后的可见性；模型调用沿用现有 AI 执行策略的取消和响应预算。 |

定时与后台业务任务已有 [Tasks／Coravel](../MS.Microservice.Tasks/README.md) 组件，后续编排优先复用其持久任务与执行能力。Saga、多租户等扩展仍需具体应用用例和独立验收条件。

## 测试夹具复用

需要推进虚拟时间和触发定时器的测试可先在所属测试项目使用 `Microsoft.Extensions.TimeProvider.Testing` 的 `FakeTimeProvider`。多个套件重复维护相同 HTTP 交互时再评估 WireMock.Net，并保留 S3 对签名、请求和响应的协议断言。若真实数据库集成测试的重建耗时已成为瓶颈，再比较 Respawn 清理数据后的隔离效果与总耗时。出现跨项目复用后再决定共享测试包的内容。[S3 测试服务器](../test/MS.Microservice.Storage.S3.Tests/S3WireServer.cs) · [消息测试夹具](../MS.Microservice.Messaging/test/MS.Microservice.Messaging.IntegrationTests/README.md)
