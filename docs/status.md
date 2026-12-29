# 当前状态
更新：2026-12-29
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

2026-12-29 T-20261229-LOCALIZATION-FIX 已完成。关闭时保留原始响应，合并服务入口，按业务原因读取资源。见[验收记录](validation/T-20261229-LOCALIZATION-FIX/summary.md)。

2026-12-29 T-20261229-LOCALIZATION-HOSTS 已完成。Reference 和 Lab 支持配置开关，318 项相关测试通过。见[验收记录](validation/T-20261229-LOCALIZATION-HOSTS/summary.md)。

2026-12-29 T-20261229-LOCALIZATION 已完成。两个本地化包已接入 Reference，6 个测试项目共 311 项通过，仓库外发布产物可加载中文资源。见[验收记录](validation/T-20261229-LOCALIZATION/summary.md)。

T-20261224-MEAI-P5-REGRESSION 仍受阻。用户禁止启动 Docker，缺少独立 Redis 实例。待补齐容器构建、健康检查与消息恢复验证后再评估回退演练，暂不发布。

P5 第 4 项[全仓回归](validation/T-20261224-MEAI-P5-REGRESSION/summary.md)部分完成。独立副本 4,713 通过、0 失败、160 跳过，历史 13 项失败全部通过。视频去水印 4 项已修复，原 160 项跳过中累计 146 项通过、14 项受阻。分析器高危依赖已修复，全仓 138 个项目审计无命中。PostgreSQL 16 和 17 恢复各 9/9。修复 Excel 性能测试管道等待，启用基线后 191/191。

2026-12-24 T-20261224-MEAI-P5-CONSUMER 已完成 P5 第 3 项。七包分别按 `1.0.0` 和 `1.0.0-rc.1` 在干净宿主验证，使用 `1.0.0` 批次包内 DLL 的相关测试 714/714。P0 旧契约不兼容。全仓回归和回退演练待做，尚未发布。见[验收记录](validation/T-20261224-MEAI-P5-CONSUMER/summary.md)。

2026-12-24 T-20261224-MEAI-P5-API 已完成 P5 第 1、2 项。七个 AI 包统一到 `1.0.0`，两种本地打包各 20 包。当前 API 门禁 22/22，原始基线仍检出三包的 18 条破坏性差异。独立消费、全仓回归和回退演练待做，尚未发布。见[验收记录](validation/T-20261224-MEAI-P5-API/summary.md)。

2026-12-24 T-20261224-MEAI-P4 已完成。修复 Schema 错误导致的格式误降级，补齐出题 HTTP 计数、Agent 重开存储和两代快照恢复验收。AI 943/943，示例与架构 394/394，历史快照 8/8，七包对照 P3 清理版通过。见[验收记录](validation/T-20261224-MEAI-SDK/summary.md#p4)。

2026-12-24 T-20261224-AI-CHAT-COMMENTS 已完成。补充 BearerChatProvider、SDK 传输、供应商路由、媒体和出题流程的中文注释，修正 Qwen 端点的 XML 引用。58 个 C# 文件仅改注释。启用 XML 文档生成的 AI Release 构建零警告、零错误，四个供应商、Core 和出题模块测试 662/662。

2026-12-24 T-20261224-MEAI-P3-CLEANUP 已完成。DeepSeek（`5d2b424`）和 Qwen（`2ff4b1c`）的普通与流式聊天已切换到 OpenAI 官方 SDK 与 MEAI，旧聊天基类已删除。两家 C01～C08、S01～S06、T01～T06 均通过。清理后 AI 890/890，示例和架构 394/394，七包对照通过。保留迁移前的 Provider 而只替换 Core 会导致类型加载失败。未连接真实云端。见[验收记录](validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P3-DEEPSEEK 与 T-20261224-MEAI-P3-QWEN 已分别验收并提交。前者通过 AI 793/793，后者通过 AI 890/890，含 12 项媒体测试。

2026-12-24 T-20261224-MEAI-P3-AZURE-RESPONSES 已完成。Azure Responses 普通和流式调用已切换到 OpenAI SDK 和 MEAI，删除原适配器。R01～R05、T01～T06 离线通过。AI 706/706，示例与架构 394/394，七包对照 8498d5c 通过。未验证真实云端。见[验收记录](validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P3-AZURE-CHAT 已完成。Azure Chat Completions 普通和流式请求已切换到官方 OpenAI SDK 和 MEAI，重试固定部署。AI 649/649，示例和架构 394/394，七包对照 P2.2 通过。固定 API 基线和全仓 13 项非 AI 测试仍失败。见[验收记录](validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P22 已完成。OpenAI Chat Completions 的普通及流式调用已切换到官方 SDK 与 MEAI。AI 566/566，样例与架构 394/394，七包与 P2 的 API 对照通过。固定 API 基线与 13 项非 AI 测试仍失败。见[验收记录](validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P21 已完成。按可观察行为验收官方 SDK 和 MEAI，AI 549/549（含数据库恢复 9 项），六种故障均被捕获。下一步 P2.2，生产代码仍为 P2。 见[验收记录](validation/T-20261224-MEAI-SDK/summary.md)。

2026-12-24 T-20261224-MEAI-P2 已完成。AI 546 项通过，生产代码较 P0 减少 348 行。保留单一 HTTP 实现，SDK 仅作离线对照，暂停 P3。固定 API 基线和全仓 13 项非 AI 测试未通过。见[实施记录](validation/T-20261224-MEAI/summary.md)。

2026-12-24 T-20261224-MEAI-P1 已完成。Chat 入口和调用方已直接切换到 IChatClient，AI 全量 533 项、两组样例和架构 394 项通过。三个 AI 包有破坏性 API 变更。见[实施记录](validation/T-20261224-MEAI/summary.md)。

2026-12-24 T-20261224-MEAI-P0 已完成。七包 API、旧调用方及 527 项测试通过，含 PostgreSQL 恢复 9 项。见[实施记录](validation/T-20261224-MEAI/summary.md)。

2026-12-24 [Microsoft.Extensions.AI 改造设计](../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md) 已整理 P0～P5 和 25 条验收用例。该提案中的工作量和精简收益是实施前估算。

2026-12-23 [离线快照替换](../MS.Microservice.AI/src/MS.Microservice.AI.AgentHarness.Adapters/LocalRunStore.cs) 仅遇到 Windows 错误 1175 时才在持锁期间重试替换，最多三次。工作盘和系统盘临时目录各跑三轮，每轮 249 项全部通过。

2026-12-23 [Agent Harness V1.1 复审修复](validation/T-20261223-AGENT-HARNESS-FOLLOWUP/summary.md) 六个阶段完成。Harness 250 项全部通过，全仓 4,224 项通过、160 项原有跳过、0 项失败。旧版离线存储写回会丢失新增审计标记，回退前须验证。

2026-12-23 [Agent Harness V1.1 P4](validation/T-20261223-AGENT-HARNESS-V11-P4/summary.md) 已用合同审核验证三领域复用，共享代码与 519aeef 一致。194 项 Harness 测试全部通过，全仓 4,167 项通过、160 项按原有条件跳过，0 项失败。

2026-12-23 [Agent Harness V1.1 P3](validation/T-20261223-AGENT-HARNESS-V11-P3/summary.md) 已通过内核重构验收。474 项测试全部通过，8 条运行轨迹一致，旧调用方可加载新库并恢复 4 类 V1 历史运行。

2026-12-23 [Agent Harness V1.1 P2](validation/T-20261223-AGENT-HARNESS-V11-P2/summary.md) 已通过领域契约验收。冻结版本输入、按步号选择证据、DTO 参数与脱敏审计已接入，471 项测试通过。

2026-12-23 [Agent Harness V1.1 P1](validation/T-20261223-AGENT-HARNESS-V11-P1/summary.md) 已通过运行安全验收。外层事务回滚不再造成重复写入，授权核对不恢复采购权限。AI、示例及架构测试共 444 项通过。

2026-12-22 [Agent Harness V1 P6](validation/T-20261222-AGENT-HARNESS-P6/summary.md) 客服和采购已独立接入，内核与 P5 保持一致。112 项相关测试全部通过，全仓 4,085 项通过、160 项跳过、0 项失败。

2026-12-22 [Agent Harness V1 P5](validation/T-20261222-AGENT-HARNESS-P5/summary.md) 已通过高风险写入验收。四次并发批准仅生效一次，两次进程退出后只保留一笔外部记录。

2026-12-22 [Agent Harness V1 P4](validation/T-20261222-AGENT-HARNESS-P4/summary.md) 已通过安全写入验收。三个进程退出点恢复后都只有一次外部写入，无法确定结果时保持待核对。

2026-12-22 [Agent Harness V1 P3](validation/T-20261222-AGENT-HARNESS-P3/summary.md) 已通过持久化和恢复验收。PostgreSQL 16.4 上验证了进程退出、并发领取、旧回执隔离与事务回滚。

2026-12-22 [Agent Harness V1 P2](validation/T-20261222-AGENT-HARNESS-P2/summary.md) 已通过模型与工具边界验收。AI 解决方案 302 项测试和 46 项架构测试通过。

2026-12-22 [Agent Harness V1](agent-harness-v1/README.md) 已完成[第一阶段验收](validation/T-20261222-AGENT-HARNESS-P1/summary.md)。脚本模型、只读工具和独立验收器在内存中跑通，AI 解决方案 285 项测试通过，含新增的 24 项。

2026-12-16 项目和 Copilot 入口已同步 Harness v4。出题模块的生成、审查与修复共用[输入边界](../MS.Microservice.AI/src/MS.Microservice.AI.QuestionGeneration/docs/ARCHITECTURE.md#8-prompt-数据边界)。AI 解决方案 Release 测试 261 项通过，含出题模块 29 项。测试使用模拟请求验证消息分离，未测真实模型的抗注入效果。

2026-12-16 [仓库排查及剩余问题修复](validation/T-20261216-AUDIT/summary.md) 已归档。整解 Release 构建 0 警告、0 错误，3,971 项通过、0 项失败、160 项跳过。渲染及任务队列重点测试连续 3 轮通过。Lab 示例库改由显式命令初始化，17 个包通过 .NET 11 API 基线检查。

2026-12-15 [清单修复与回归](validation/T-20261215-FIXES/summary.md) 已完成。C# 大括号和排版诊断恢复为构建门禁。全解 Release 构建无警告或错误，3,951 项通过、0 项失败、160 项跳过。SSE、MD5、旧调用程序和文档站点已做本机验证。

2026-12-14 [CodeQL 复核](validation/T-20261214-CODEQL/summary.md#推送后复核) 中原 6 条已标为修复。针对同一删除路径的告警 7 补充目录边界检查，Core 和 Lab 共 1,604 项通过。远端 CI 在固定 net10.0 基线与 net11.0 的兼容性检查报告 PKV006。

2026-12-14 [构建规则与 CI 验收](validation/T-20261214-CI/summary.md) 已通过本地检查。全解 3,928 项通过、160 项跳过，行覆盖率 84.8%，分支覆盖率 80.1%。C# CodeQL 默认设置已在 GitHub 启用，首次扫描的 4 条高危、2 条中危告警待核实。覆盖率工作流和 Dependabot 周更配置已完成本地验收。

2026-12-14 [仓库排查与回归](validation/T-20261214-AUDIT/summary.md) 修复 Core 取消传播、Lab 用户更新、ZIP 发布和 Windows Job 测试。Rendering 和 Notifications 使用 C 盘独立输出目录，系统 dotnet 加载测试宿主。全解 Release 构建通过，3,928 项通过、0 项失败、160 项跳过。原 15 项失败全部复验通过。
历史后续：发布方确认替代 EventBus 在消费者包源可用后，安排弃用窗口与破坏性版本评审。[发布后续](framework-optimization-roadmap.md#旧进程内总线的删除窗口)

2026-12-14 [技能分发](../.github/skills/README.md)保留 C# 审查入口、参考资料和采集脚本，评测集只在 ai-skills 维护。隔离用户目录下 Copilot 离线发现 6 个项目技能，采集器自检和 net11.0 样例通过。
Baseline: 51392897

2026-12-14 更新项目指令和 C# 审查副本。E01–E10 覆盖只读边界、验证证据与缺失技能。配对回答和限制见 ai-skills 仓库 `workspaces/astra-63/README.md`。本轮未改业务代码、示例或文章。

Core 的旧总线已标记弃用，Reference 和 Lab 可选用 URL 段版本控制，Lab 增加租户笔记。整解 Release 构建 0 警告、0 错误，八套测试 1,894 通过、15 跳过。EventBus 与 Threading 的 23 个基准场景均取得 .NET 11 子进程测量结果。[第二档集成验收](validation/T-TIER2/summary.md)

Core 的 Rx 扩展已独立打包，Lab 已移除 Application Insights、更新加密依赖并补齐后台 CSV 的 Swagger 说明。默认遥测管线已订阅 Npgsql。Core、Observability、ASP.NET Core、Lab 共 1,718 项通过，15 项跳过。[包消费、测试及 API 对照](validation/T-20261211-DEPENDENCIES/summary.md)

值对象支持从公开实例属性推断成分，显式清单沿用原顺序。生成器 Release 构建通过，值对象测试 7 项通过，独立 NuGet 消费匹配 16 处诊断。[使用说明](../build/MS.Microservice.ValueObjects.Generator/README.md)

Reference 外部身份和 Lab 搜索版本来源已接入多属性值对象。整解 Release 构建及 142 项回归通过。[接入复查](validation/T-VO-ADOPTION/summary.md)

值对象 0.1.1 修复动态构造和三项声明诊断。无值对象样本中，VO003 每轮分配由 13.42 降至 0.53 MB；整解 Release 构建及 34 项定向测试通过。[正确性与性能测量](validation/T-VO-PERF/summary.md)

多属性值对象支持工厂、规范化后的相等比较和 VO003 构造诊断。Reference 订单已接入，真实包消费、整解 Release 构建及 45 项定向测试通过。[值对象验收](validation/T-VO/summary.md)

显式事件族和强类型任务契约均可独立打包。Lab 已接入两个生成器和 Mapperly。枚举与列映射已实测，敏感字段继续使用缓存的投影计划；重试日志、通知收件箱和密码正则已接入内置生成器。整解 Release 构建通过，相关测试 238 项全部通过。[七项验收、测量与兼容性差异](validation/T-SG/summary.md)

Core 的 JSON 和正则入口已标注内置语法。Excel 换行符和 Reference 档案动作使用 `MS.Choice`。工具 1.0.1 收紧了补全触发，每 512 次合法传参和赋值少分配约 252 KiB。[工具用法](../build/MS.Microservice.StringSyntax.Analyzers/README.md) · [接入验收](validation/T-STRINGSYNTAX/summary.md) · [性能测量](validation/T-STRINGSYNTAX-PERF/summary.md)

GitHub Packages 已随 `master` 推送发布首批 18 个 `0.1.0` 包。后续按指南改版本、推送并确认包版本。[发包指南](components/consumption.md#推送项目配置到-github-packages) · [验收记录](validation/T-20261204-GITHUB-PACKAGES/summary.md)

AI、AspNetCore、Caching、Logging 可随 `nuget-v` 标签的 GitHub Release 发布 18 个 NuGet 包。本地打包、包消费和发布重试验证通过，首次远端发布待接入 Trusted Publishing。[接入步骤](components/consumption.md#从-github-release-发布到-nugetorg) · [验收记录](validation/T-20261204-NUGET-RELEASE/summary.md)

Lab 的商品 CSV 可以交给后台任务。完成后能下载行级错误报告，也能把本次导入的商品导出来。取消时可以查已经提交的数量。[CSV 实现和验收](../MS.Microservice.Tasks/docs/data-transfer-jobs-design.md)

SelfManaged 消息实验可以按同一个 ID 查 Outbox 和 Inbox。暂停和恢复 RabbitMQ 时，可以看到发布端和消费端各自记录的状态。 [查询实现](../MS.Microservice.Messaging/docs/lab-message-status-design.md)

Lab 可把文档和删除版本写入 SQLite 登记。索引丢失后可以停机重建，旧目录可用时还能追平后回切。 [索引恢复](../src/MS.Microservice.Search/docs/index-synchronization-design.md) · [三项实验入口](framework-feature-design.md)

SMTP 国际化域名、题目评审和 Lab 事件追加失败后的跟踪已修复，任务面板支持按需读取状态列。全解 3,928 通过、14 失败、109 跳过。见[代码对照、设计与验收](validation/T-B7-MODULE-REVIEW/summary.md)。

SqlSugar 嵌套事务、Wolverine 死信列表与重放、S3 签名与元数据已修复。三个改动包定向复跑 81 项全部通过；全解剩余 14 项渲染与证书测试失败。[第六批代码对照和验收](validation/T-B6-MODULE-REVIEW/summary.md)

安全页 91 个 Dependabot 告警已收敛为 4 份清单的版本升级：Pillow 13.0.0、mkdocs-material 9.7.7、pymdown-extensions 11.0.1 与 defuddle 0.19.13。Media 的 233 项 Release 测试和文档站构建均已通过。[清单刷新与验证](validation/DEPENDENCY-SECURITY-REFRESH/summary.md)

Notifications 游标续页、SelfManaged Outbox 重放和 Observability 注册已按模块完成。全解 Release 3,910 通过、0 失败、108 跳过。[第五批设计说明和验收](validation/T-B5-MODULE-REVIEW/summary.md)

仓库维护的文档使用 Mermaid 展示调用分支、消息时序和状态迁移。示例见 [Outbox 重试与重放](Messaging-Inbox-Outbox-With-Wolverine.md#状态)、[缓存读取与回源](../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/design.md#依赖与读取流程)和 [Paxos 协议流程](patterns-of-distributed-systems/Paxos.md#协议流程)。

Media 音轨裁剪、NLog 等级路由与 ASP.NET Core 停机就绪响应已修复。全解 Release 测试 3,897 通过、0 失败、108 跳过。[第四批技术说明和验收](validation/T-B4-MODULE-REVIEW/summary.md)

文档站的分类目录同时覆盖项目首页与文档中心，构建会检查正文入口、全文索引、站内锚点和图片。[文档发现与发布方式](documentation-site.md)

Caching 的字符串和字节数组使用 v2 键区分缺失与空内容，AI、Persistence 和 Documents 的生成错误、字段级审计原值和互斥文本分支也已修复。带真实 Redis 的全解 Release 测试 3,814 通过、0 失败、157 跳过。[第三批技术文档与验收](validation/T-B3-MODULE-REVIEW/summary.md)

Idempotency 响应完成、Tasks 超时回调、RabbitMQ 取消订阅恢复和 Caching 回源名额释放已修复。全解 Release 3,794 通过、0 失败、158 跳过。缓存空值编码的兼容边界已记录。[第二批代码对照与验收](validation/T-20261130-MODULE-REVIEW-2/summary.md)

Excel、Audio、Core、Search、Swagger、HTTP 重试与 Redis 就绪探针的行为修复已按模块提交。全解 Release 串行测试 3788 通过、0 失败、158 跳过，本轮七个包的公开 API 对比通过。[代码前后对照与验收索引](validation/T-20261130-MODULE-REVIEW/summary.md)

Caching 建键直接写入带长度前缀的 UTF-8 临时缓冲，短输入即时建键并命中的分配从 616 降至 232 B/次。[键格式与基准](../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/key-performance.md) · [实库和宿主验收](validation/CACHING-KEY-PERF/summary.md)

Idempotency 现可在栈缓冲中生成兼容历史记录的指纹，重试时按指纹选择响应正文。见[查询图解与新旧基准](../MS.Microservice.Idempotency/docs/lookup-performance.md)及[模块、宿主与编译模型验收](validation/IDEMPOTENCY-LOOKUP-PERF/summary.md)。

Persistence 在一次保存内复用审计 JSON 写入缓冲；Tasks 收尾时只读取尝试历史与重排所需的字段。见[审计批次的分配与字节预算](validation/PERSISTENCE-AUDIT-BUFFERS/summary.md)和[任务完成事务的大、小正文对照](validation/TASKS-FINALIZATION-PERF/summary.md)。

Messaging 的 RabbitMQ 编码器先检查正文大小，SelfManaged 的死信列表仅读取摘要字段。[查询图解、基准与回归验收](validation/MESSAGING-PAYLOAD-COSTS/summary.md)

Media 条码识别直接填充 ZXing 亮度平面，BiRefNet 抠图复用本次推理的输出张量计算概率。见[条码缓冲示意图](../MS.Microservice.Media/docs/codes.md)、[抠图资源边界](../MS.Microservice.Media/docs/background-removal-design.md)和[耗时、分配与输出对照](validation/MEDIA-PIXEL-BUFFERS/summary.md)。

Logging 的请求作用域每次少分配 32 B，NLog 请求字段改为单次读取，Serilog 提前过滤已关闭的等级并减少空属性事件的分配。见[代码解析](../MS.Microservice.Logging/docs/request-logging-performance.md)和[性能与回归验收](validation/LOGGING-HOT-PATHS/summary.md)。

Documents 与 Documents.Rendering 已优化 DOCX 展开与模板工作副本、PDF 快照、HTML 资源准备和输出帧复制。见[文档处理点评](../MS.Microservice.Documents/src/MS.Microservice.Documents/docs/performance-review.md)、[渲染点评](../MS.Microservice.Documents/src/MS.Microservice.Documents.Rendering/docs/performance-review.md)和[测试与新旧基准](validation/DOCUMENTS-RENDERING-PERF/summary.md)。

[ArrayBufferWriter 使用指南](basic-concept/array-buffer-writer.md)收录五组可运行示例，可对照收件箱的缓冲区复用与 JSON 输出阅读。[示例验证记录](validation/ARRAY-BUFFER-WRITER-GUIDE/summary.md)

收件箱读取通知和已读回执时，在复用缓冲区内完成解析并返回值和单文件字节数。[代码对照](../src/MS.Microservice.Notifications/docs/notification-performance.md#为什么要在读取方法内把字节变成对象) · [回归与复测](validation/INBOX-JSON-BUFFER/summary.md)

Swagger 的服务注册已按容器去重，Threading 的同键等待者直接复用在途任务，批处理按整数区间分发下标。见[Swagger 评审笔记](../src/MS.Microservice.Swagger/docs/performance-review.md)、[Threading 评审笔记](../src/MS.Microservice.Threading/docs/performance-review.md)和[性能及兼容性验收](validation/SWAGGER-THREADING-PERF/summary.md)。

Notifications 的收件箱分页、回执、模板和短信参数，以及 Search 的长文档摘要、指纹和分页签名已完成优化。见[通知笔记](../src/MS.Microservice.Notifications/docs/notification-performance.md)、[搜索笔记](../src/MS.Microservice.Search/docs/search-performance.md)和[同机基准与兼容性验收](validation/NOTIFICATIONS-SEARCH-PERF/summary.md)。

CSV 写入器已支持跨行复用字符块、自定义分隔符查找表复用和按引号密度转义，行末写入触发取消后会停止枚举。见[源码与示例](../src/MS.Microservice.Excel/docs/csv-performance.md)和[基准与回归验收](validation/CSV-WRITE-BLOCKS/summary.md)。

EventSourcing 的 Lab 读取适配器和 Excel 的 CSV、工作簿、校验及颜色表已完成性能检查。见[前后基准与验收](validation/EVENTSOURCING-EXCEL-PERF/summary.md)。

EventBus 已优化订阅注册和并发名称查询，保留同名事件的首次类型绑定与处理器去重语义。见[源码图解](../src/MS.Microservice.EventBus/docs/subscription-performance.md)和[验收记录](validation/EVENTBUS-SUBSCRIPTIONS/summary.md)。

EventBus 的进程内发布已接通本包处理器的 `Handle`，见[可运行示例](../src/MS.Microservice.EventBus/samples/basic-usage.md)和[消费验收](validation/EVENTBUS-DISPATCH/summary.md)。

Core 已完成全模块性能检查，函数式链表保留不可变结构、惰性投影与左折叠。见[源码导读](../src/MS.Microservice.Core/docs/performance-review.md)和[验收记录](validation/CORE-PERFORMANCE/summary.md)。

Audio 的 WAV 混音、单声道转立体声和多段合并已降低耗时与托管分配，见[优化笔记](../src/MS.Microservice.Audio/docs/wav-processing-performance.md)和[性能验收](validation/AUDIO-PROCESSING-PERF/summary.md)。

文件格式探测与 WAV 元数据入口的耗时和分配对照，以及其余路径的复现结果，见[Audio 检查验收](validation/AUDIO-INSPECTION-PERF/summary.md)。

Audio 的 MP3 样本格式、跨容器直拷、PCM8 静音和演示流生命周期问题均已修复，见[回归验收](validation/AUDIO-ENCODING-REGRESSIONS/summary.md)。

AspNetCore、Caching 和 Documents 已按模块组织源码和测试，详见[目录整理验收](validation/PROJECT-DIRECTORY-LAYOUT/summary.md)。

.NET 11 官方包已对齐，EF Core 与 CLI 保持兼容的 `10.0.15`，详见[验收记录](validation/NET11-OFFICIAL-PACKAGES/summary.md)。Azure Lab 已验证同一个 `Assistant` 场景可切换两个真实 Chat 部署，见[Azure 验收记录](validation/AZURE-ASSISTANT-LAB/summary.md)。
