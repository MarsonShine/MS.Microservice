# 当前任务
Status: in_progress
Task: T-20261229-LAB-RBAC
Next: 核实真实令牌下工具与租户的资源归属，统一已认证主体，再完成验收记录。

2026-12-29 T-20261229-LAB-RBAC 第八阶段已完成。Lab 使用 Autofac 适配器 9.0.0。启用本地分片后可同时解析权限和分片服务，PostgreSQL 授权演练通过。Lab 504 项通过、15 项跳过，架构 47 项通过。

2026-12-29 T-20261229-LAB-RBAC 第七阶段已完成。Wolverine 使用单个结果返回修改状态，原处理器方法保留。Lab 503 项通过，15 项跳过。PostgreSQL 上已验证登录、角色目录、建号及两条修改路径，额外配置分片时发现容器构建失败。

2026-12-29 T-20261229-LAB-RBAC 第六阶段已完成。记录已认证修改人，先校验角色变更权限再读取目录，未匹配路由保留 404。Lab 通过 502 项，跳过 15 项，架构测试 47 项通过。额外演练发现普通修改路径在 Wolverine 解析处理器时失败。

2026-12-29 T-20261229-LAB-RBAC 第五阶段已完成。显式权限用 EXISTS 判断，登录只加载用户和角色。Lab 相关测试 287 项、架构测试 47 项通过。独立 PostgreSQL 18 轮测量中，50 个角色的混合请求 P95 从 298.48 降至 28.82 毫秒。

2026-12-29 T-20261229-LAB-RBAC 第四阶段已完成。管理查询指定 Activation schema，用户列表为无角色账号返回空数组。独立 PostgreSQL 已复现并验证修复 42P01 和空值绑定异常。Lab 相关测试 285 项通过。

2026-12-29 T-20261229-LAB-RBAC 第三阶段已完成。迁移器支持显式规范旧权限和初始化独立管理员。Lab 相关测试 284 项通过，独立 PostgreSQL 16.16 连续迁移更新 1 条、0 条，管理员权限核对通过。另发现管理查询在默认搜索路径下报 42P01。

2026-12-29 T-20261229-LAB-RBAC 第二阶段已完成。Bearer 只接受本地令牌，校验主体和账号状态。权限清单按 ID 及当前有效角色读取，未标注端点默认要求登录。Lab Release 相关测试 280 项通过。

2026-12-29 T-20261229-LAB-RBAC 第一阶段已完成。用户管理操作使用显式策略，变更角色和代他人重置密码另行授权，操作人取自已认证 ID。Lab Release 相关测试 272 项通过，含 HTTP 和 SQLite 回归。

2026-12-29 T-20261229-LOCALIZATION-FIX 已完成。关闭时保留原始响应，合并服务入口，按业务原因读取资源。见[验收记录](../validation/T-20261229-LOCALIZATION-FIX/summary.md)。

2026-12-29 T-20261229-LOCALIZATION-HOSTS 已完成。Reference 和 Lab 支持配置开关，318 项相关测试通过。见[验收记录](../validation/T-20261229-LOCALIZATION-HOSTS/summary.md)。

2026-12-29 T-20261229-LOCALIZATION 已完成。两个本地化包已接入 Reference，6 个测试项目共 311 项通过，仓库外发布产物可加载中文资源。见[验收记录](../validation/T-20261229-LOCALIZATION/summary.md)。

T-20261224-MEAI-P5-REGRESSION 仍受阻。用户禁止启动 Docker，缺少独立 Redis 实例。待补齐容器构建、健康检查与消息恢复验证后再评估回退演练，暂不发布。

P5 第 4 项[全仓回归](../validation/T-20261224-MEAI-P5-REGRESSION/summary.md)部分完成。独立副本 4,713 通过、0 失败、160 跳过，历史 13 项失败全部通过。视频去水印 4 项已修复，原 160 项跳过中累计 146 项通过、14 项受阻。分析器高危依赖已修复，全仓 138 个项目审计无命中。PostgreSQL 16 和 17 恢复各 9/9。修复 Excel 性能测试管道等待，启用基线后 191/191。

2026-12-24 T-20261224-MEAI-P5-CONSUMER 已完成 P5 第 3 项。七包分别按 `1.0.0` 和 `1.0.0-rc.1` 在干净宿主验证，使用 `1.0.0` 批次包内 DLL 的相关测试 714/714。P0 旧契约不兼容。全仓回归和回退演练待做，尚未发布。见[验收记录](../validation/T-20261224-MEAI-P5-CONSUMER/summary.md)。

2026-12-24 T-20261224-MEAI-P5-API 已完成 P5 第 1、2 项。七个 AI 包统一到 `1.0.0`，两种本地打包各 20 包。当前 API 门禁 22/22，原始基线仍检出三包的 18 条破坏性差异。独立消费、全仓回归和回退演练待做，尚未发布。见[验收记录](../validation/T-20261224-MEAI-P5-API/summary.md)。

2026-12-24 T-20261224-MEAI-P4 已完成。修复 Schema 错误导致的格式误降级，补齐出题 HTTP 计数、Agent 重开存储和两代快照恢复验收。AI 943/943，示例与架构 394/394，历史快照 8/8，七包对照 P3 清理版通过。见[验收记录](../validation/T-20261224-MEAI-SDK/summary.md#p4)。

2026-12-24 T-20261224-AI-CHAT-COMMENTS 已完成。补充 BearerChatProvider、SDK 传输、供应商路由、媒体和出题流程的中文注释，修正 Qwen 端点的 XML 引用。58 个 C# 文件仅改注释。启用 XML 文档生成的 AI Release 构建零警告、零错误，四个供应商、Core 和出题模块测试 662/662。

2026-12-24 T-20261224-MEAI-P3-CLEANUP 已完成。DeepSeek（`5d2b424`）和 Qwen（`2ff4b1c`）的普通与流式聊天已切换到 OpenAI 官方 SDK 与 MEAI，旧聊天基类已删除。两家 C01～C08、S01～S06、T01～T06 均通过。清理后 AI 890/890，示例和架构 394/394，七包对照通过。保留迁移前的 Provider 而只替换 Core 会导致类型加载失败。未连接真实云端。见[验收记录](../validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P3-DEEPSEEK 与 T-20261224-MEAI-P3-QWEN 已分别验收并提交。前者通过 AI 793/793，后者通过 AI 890/890，含 12 项媒体测试。

2026-12-24 T-20261224-MEAI-P3-AZURE-RESPONSES 已完成。Azure Responses 普通和流式调用已切换到 OpenAI SDK 和 MEAI，删除原适配器。R01～R05、T01～T06 离线通过。AI 706/706，示例与架构 394/394，七包对照 8498d5c 通过。未验证真实云端。见[验收记录](../validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P3-AZURE-CHAT 已完成。Azure Chat Completions 普通和流式请求已切换到官方 OpenAI SDK 和 MEAI，重试固定部署。AI 649/649，示例和架构 394/394，七包对照 P2.2 通过。固定 API 基线和全仓 13 项非 AI 测试仍失败。见[验收记录](../validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P22 已完成。OpenAI Chat Completions 的普通及流式调用已切换到官方 SDK 与 MEAI。AI 566/566，样例与架构 394/394，七包与 P2 的 API 对照通过。固定 API 基线与 13 项非 AI 测试仍失败。见[验收记录](../validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P21 已完成。按可观察行为验收官方 SDK 和 MEAI，AI 549/549（含数据库恢复 9 项），六种故障均被捕获。下一步 P2.2，生产代码仍为 P2。 见[验收记录](../validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P2 已完成。AI 546 项通过，生产代码较 P0 减少 348 行。保留单一 HTTP 实现，SDK 仅作离线对照，暂停 P3。固定 API 基线和全仓 13 项非 AI 测试未通过。见[实施记录](../validation/T-20261224-MEAI/summary.md)。

2026-12-24 T-20261224-MEAI-P1 已完成。Chat 入口和调用方已直接切换到 IChatClient，AI 全量 533 项、两组样例和架构 394 项通过。三个 AI 包有破坏性 API 变更。见[实施记录](../validation/T-20261224-MEAI/summary.md)。

2026-12-24 T-20261224-MEAI-P0 已完成。七包 API、旧调用方及 527 项测试通过，含 PostgreSQL 恢复 9 项。见[实施记录](../validation/T-20261224-MEAI/summary.md)。

2026-12-24 T-20261224-MEAI-DESIGN 已完成[分阶段设计](../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md)。已核对本地链接、表格、用例编号和 JSON 样例。P0～P2 的实施情况见上方各阶段记录。

2026-12-23 T-20261223-HARNESS-REPLACE 已完成。[8 项故障注入测试](../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/LocalRunStoreTests.cs) 验证替换次数、取消、读锁和审批后写入。工作盘和系统盘各三轮，内核 191 项、示例 58 项每轮全部通过，含原先失败的 9 项。

2026-12-23 [阶段验收](../validation/T-20261223-AGENT-HARNESS-FOLLOWUP/summary.md) 六个阶段完成。Harness 250 项全部通过，全仓 4,224 项通过、160 项原有跳过、0 项失败。旧版离线存储写回会丢失新增审计标记，回退前须验证。

2026-12-23 [Agent Harness V1.1 P4](../validation/T-20261223-AGENT-HARNESS-V11-P4/summary.md) 已用合同审核验证三领域复用，共享代码与 519aeef 一致。194 项 Harness 测试全部通过，全仓 4,167 项通过、160 项按原有条件跳过，0 项失败。

2026-12-23 [Agent Harness V1.1 P3](../validation/T-20261223-AGENT-HARNESS-V11-P3/summary.md) 已通过内核重构验收。474 项测试全部通过，8 条运行轨迹一致，旧调用方可加载新库并恢复 4 类 V1 历史运行。

2026-12-23 [Agent Harness V1.1 P2](../validation/T-20261223-AGENT-HARNESS-V11-P2/summary.md) 已通过领域契约验收。冻结版本输入、按步号选择证据、DTO 参数与脱敏审计已接入，471 项测试通过。

2026-12-23 [Agent Harness V1.1 P1](../validation/T-20261223-AGENT-HARNESS-V11-P1/summary.md) 已通过运行安全验收。外层事务回滚不再造成重复写入，授权核对不恢复采购权限。AI、示例及架构测试共 444 项通过。

2026-12-22 [Agent Harness V1 P6](../validation/T-20261222-AGENT-HARNESS-P6/summary.md) 客服和采购已独立接入，内核与 P5 保持一致。112 项相关测试全部通过，全仓 4,085 项通过、160 项跳过、0 项失败。

2026-12-22 [Agent Harness V1 P5](../validation/T-20261222-AGENT-HARNESS-P5/summary.md) 已通过高风险写入验收。四次并发批准仅生效一次，两次进程退出后只保留一笔外部记录。

2026-12-22 [Agent Harness V1 P4](../validation/T-20261222-AGENT-HARNESS-P4/summary.md) 已通过安全写入验收。三个进程退出点恢复后都只有一次外部写入，无法确定结果时保持待核对。

2026-12-22 [Agent Harness V1 P3](../validation/T-20261222-AGENT-HARNESS-P3/summary.md) 已通过持久化和恢复验收。PostgreSQL 16.4 上验证了进程退出、并发领取、旧回执隔离与事务回滚。

2026-12-22 [Agent Harness V1 P2](../validation/T-20261222-AGENT-HARNESS-P2/summary.md) 已通过模型与工具边界验收。AI 解决方案 302 项测试和 46 项架构测试通过。

2026-12-22 [Agent Harness V1 第一阶段](../validation/T-20261222-AGENT-HARNESS-P1/summary.md) 已完成，只读循环验收通过。按要求停在第一阶段。

2026-12-16 已完成 Harness v4 同步和出题请求数据隔离，验证范围见[当前状态](../status.md)。

2026-12-16 [仓库排查及剩余问题修复](../validation/T-20261216-AUDIT/summary.md) 已归档。整解 Release 构建 0 警告、0 错误，3,971 项通过、0 项失败、160 项跳过。渲染及任务队列重点测试连续 3 轮通过。Lab 示例库改由显式命令初始化，17 个包通过 .NET 11 API 基线检查。

2026-12-15 [清单修复与回归](../validation/T-20261215-FIXES/summary.md) 已完成。C# 大括号和排版诊断恢复为构建门禁。全解 Release 构建无警告或错误，3,951 项通过、0 项失败、160 项跳过。SSE、MD5、旧调用程序和文档站点已做本机验证。

2026-12-14 [首次 C# 扫描 6 条告警](../validation/T-20261214-CODEQL/summary.md#推送后复核) 均已标为修复。告警 7 的存储路径检查已通过本地回归。API 基线兼容性问题仍待处理。

2026-12-14 [T-20261214-CI 验收](../validation/T-20261214-CI/summary.md) 完成。构建诊断、52 份覆盖率报告和 Dependabot 配置已在本地验证。GitHub C# CodeQL 已启用，6 条开放告警待核实。CI 工件上传和首批更新 PR 待配置进入默认分支后验证。

2026-12-14 [仓库排查](../validation/T-20261214-AUDIT/summary.md) 原 15 项失败已全部复验通过。HTML 和 SMTP 的本机输出目录、测试宿主设置及对照证据已记录，未改仓库默认配置。
历史后续：第二档四项本地实现已归档。固定 SDK 基线限制、依赖告警和旧 API 的发布窗口见[集成验收](../validation/T-TIER2/summary.md)与[路线图](../framework-optimization-roadmap.md)。

2026-12-14 [技能分发](../../.github/skills/README.md)保留 C# 审查入口、参考资料和采集脚本，评测集只在 ai-skills 维护。隔离用户目录下 Copilot 离线发现 6 个项目技能，采集器自检和 net11.0 样例通过。

2026-12-14 更新项目指令和 C# 审查副本。E01–E10 覆盖只读边界、验证证据与缺失技能。配对回答和限制见 ai-skills 仓库 `workspaces/astra-63/README.md`。本轮未改业务代码、示例或文章。

Lab 依赖清理、Npgsql 追踪与 Rx 拆包已完成本地验收。[测试和包消费记录](../validation/T-20261211-DEPENDENCIES/summary.md) · [后续组件与依赖计划](../framework-optimization-roadmap.md)

StringSyntax 工具 1.0.1 的补全触发、候选和编译诊断已完成新旧版本对照。[测试与性能记录](../validation/T-STRINGSYNTAX-PERF/summary.md)

Core、Excel 与 Reference 已接入 StringSyntax。全解 Release 构建、编译诊断、编辑器候选及独立项目消费已验证。[验收记录](../validation/T-STRINGSYNTAX/summary.md)

GitHub Packages 推送发布已完成首批远端验证。入口、升级示例和排错步骤见 [发包指南](../components/consumption.md#推送项目配置到-github-packages)。[验收记录](../validation/T-20261204-GITHUB-PACKAGES/summary.md)

NuGet 发布工作流已完成本地验收。AI、AspNetCore、Caching、Logging 随 `nuget-v` 标签统一打包，首次远端发布待接入 Trusted Publishing。[验收记录](../validation/T-20261204-NUGET-RELEASE/summary.md)

先完成了 [Lab 后台 CSV](../../MS.Microservice.Tasks/docs/data-transfer-jobs-design.md)。Release 验收中 Lab 定向 20 项、Tasks 42 项、Excel 169 项通过。Excel 的 19 项性能基准按原配置跳过。单独运行 Lab.DatabaseMigrator 两次，新库仍为 schema 1，已有表未重复创建。Windows 测试使用仓库 `artifacts/feature-tests-temp` 作为子进程临时目录。

随后实现了[按消息 ID 查 Outbox 与 Inbox](../../MS.Microservice.Messaging/docs/lab-message-status-design.md)。Messaging Release 168 项通过，13 个容器用例因 Docker 引擎不可用而跳过。Lab 配置、RBAC 和端点定向测试共 30 项通过，其中 3 项验证新路由的授权和挂载。

最后用[文档登记重建索引](../../src/MS.Microservice.Search/docs/index-synchronization-design.md)。Release 全解构建 0 警告、0 错误。Lab 定向 60 项、Search 10 项、架构 45 项通过。实际 Migrator 命令验证了建库重跑、两次重建和回切。站点验收收录 406 篇文档，检查 409 个 HTML 文件，0 个错误。 [三个 Lab 实验](../framework-feature-design.md)

SMTP 国际化域名、题目评审和 Lab 事件追加失败后的跟踪已修复，任务面板支持按需读取状态列。全解 3,928 通过、14 失败、109 跳过。见[代码对照、设计与验收](../validation/T-B7-MODULE-REVIEW/summary.md)。

SqlSugar 嵌套事务、Wolverine 死信列表与重放、S3 签名与元数据已修复。三个改动包定向复跑 81 项全部通过；全解剩余 14 项渲染与证书测试失败。[第六批代码对照和验收](../validation/T-B6-MODULE-REVIEW/summary.md)

安全页 91 个 Dependabot 告警已按清单收敛为 Pillow、mkdocs-material、pymdown-extensions 和 defuddle 四个版本升级，`bun.lock` 同步改写。[验收记录](../validation/DEPENDENCY-SECURITY-REFRESH/summary.md)

Notifications 游标续页、SelfManaged Outbox 重放和 Observability 注册已按模块完成。全解 Release 3,910 通过、0 失败、108 跳过。[第五批设计说明和验收](../validation/T-B5-MODULE-REVIEW/summary.md)

文档配图验收覆盖 421 份受 Git 跟踪的 Markdown。在教育图像示例之外，15 篇文档新增 25 张 Mermaid 图。`python -m mkdocs build --strict` 与 `python build/docs_site/check_site.py artifacts/docs-site` 验证了 386 篇已收录文档和 389 个 HTML 文件，0 个错误。

Media、Logging 与 ASP.NET Core 的模块提交、集成测试和文档验收均已归档。[第四批验收](../validation/T-B4-MODULE-REVIEW/summary.md)

文档站由 Pages 工作流构建，两个首页共用全仓分类目录。线上版本可通过站点根目录的 `publication.json` 与部署提交比对。[部署说明](../documentation-site.md)

本地结果为 382 篇文档全部从两个首页可达并被搜索收录，385 个 HTML 文件检查通过。桌面与移动端均验证了分类、中文搜索和离线 Mermaid 渲染。

Caching、AI、Persistence、Documents 的模块提交和全解结果见[第三批验收](../validation/T-B3-MODULE-REVIEW/summary.md)。

Idempotency、Tasks、Messaging.RabbitMQ 和 Caching 的回归、技术文档与全解验收已归档。[第二批模块检查](../validation/T-20261130-MODULE-REVIEW-2/summary.md)

七个公共模块的逐项提交和验证见[代码差异与验收索引](../validation/T-20261130-MODULE-REVIEW/summary.md)。

Caching 建键的耗时、分配及兼容性检查已完成，见[验收记录](../validation/CACHING-KEY-PERF/summary.md)。

Idempotency 请求指纹、回放和冲突查询的性能优化见[验收记录](../validation/IDEMPOTENCY-LOOKUP-PERF/summary.md)。

Persistence 和 Tasks 的首批优化已完成。[审计缓冲验收](../validation/PERSISTENCE-AUDIT-BUFFERS/summary.md) · [任务终态查询验收](../validation/TASKS-FINALIZATION-PERF/summary.md)

Messaging 的死信摘要、路由键与正文编码已完成第一轮优化，见[同机基准与回归记录](../validation/MESSAGING-PAYLOAD-COSTS/summary.md)。

Media 条码识别和 BiRefNet 抠图的第一批优化见[新旧基准、输出及回归结果](../validation/MEDIA-PIXEL-BUFFERS/summary.md)。

Logging 四个项目的耗时、分配和宿主回归结果见[验收记录](../validation/LOGGING-HOT-PATHS/summary.md)。

最近完成的文档处理与渲染性能检查见[基准与回归记录](../validation/DOCUMENTS-RENDERING-PERF/summary.md)。

ArrayBufferWriter 指南见[示例验证记录](../validation/ARRAY-BUFFER-WRITER-GUIDE/summary.md)。

收件箱 JSON 读取调整见[回归与复测](../validation/INBOX-JSON-BUFFER/summary.md)。

Swagger 与 Threading 性能检查见[代码、基准与回归记录](../validation/SWAGGER-THREADING-PERF/summary.md)。

Notifications 与 Search 性能检查见[基准与回归记录](../validation/NOTIFICATIONS-SEARCH-PERF/summary.md)。

CSV 写入优化见[性能笔记](../../src/MS.Microservice.Excel/docs/csv-performance.md)和[验收记录](../validation/CSV-WRITE-BLOCKS/summary.md)。

此前的 EventSourcing 与 Excel 性能检查见[验收记录](../validation/EVENTSOURCING-EXCEL-PERF/summary.md)。

此前的 EventBus 进程内消费实现见[验收记录](../validation/EVENTBUS-DISPATCH/summary.md)。
