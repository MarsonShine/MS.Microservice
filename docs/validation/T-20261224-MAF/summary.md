# MAF 迁移验收

基线为 `6a272a4e`，Windows x64，SDK 11.0.101。按[迁移设计](../../../MS.Microservice.AI/docs/microsoft-agent-framework-migration.md)逐阶段验收。允许删除 AgentHarness 旧 API，仓库内调用方同步迁移。保留授权、预算、审批、证据、可靠写入和领域验收。历史运行不导入，切换前须核清已生效的外部操作。

每次业务路径切换前，在相同主机、SDK、MEAI、配置、并发、样本、初始状态和故障脚本下比较。P50 和 P95 延迟（ms）增幅分别不超过 10% 和 15%，峰值内存（MiB）不超过 20%，恢复耗时（ms）不超过 15%。模型实际请求次数不得增加，越权和重复写入均须为零。用合成输入和受控传输，不双发用户请求。

## P0 依赖与客户端交接

验收要求是候选包能以仓库配置共同还原、通过 Release 编译和依赖审计，框架能实际调用 MEAI，取消后不重试，不改变生产项目依赖。

- ChatModelGateway 使用 IAIChatProvider 和指定路由，关闭路由重试。AIChatQuestionModelClient、PlanGeneratorClient 使用 IChatClient。三处均调用 GetResponseAsync，受约束路径的物理发送次数在 P1 另验。
- 仅测试项目引用 Microsoft.Agents.AI 和 Microsoft.Agents.AI.Workflows 1.29.0。二者及传递的 Microsoft.Agents.AI.Abstractions 均有 net11.0 资产，nuspec 标明 MIT。保留 MEAI 11.0.1。无需 HarnessAgent，未引入 Harness 包。
- 相比基线测试项目资产图增加 13 包，包括上述三包、MEAI、AI.Evaluation、Compliance.Abstractions、FileSystemGlobbing、ObjectPool、VectorData.Abstractions、ML.Tokenizers、OpenTelemetry.Api、Google.Protobuf、System.Numerics.Tensors。生产项目没有新增引用或发布体积变化。
- 按设计 §7.2 还原和构建 AI 解决方案，0 警告、0 错误。对 AgentHarness.Tests 执行 dotnet list package --include-transitive --vulnerable --no-restore，NuGet 未报告已知漏洞。
- dotnet test MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests -c Release --no-build --logger trx --results-directory artifacts/maf/p0 通过 222/222，无跳过。新增两项测试覆盖工作流调用 ChatClientAgent、用户消息隔离及调用中取消。只计数 MEAI 客户端调用，未连接真实云端。
## P1 工作流与单步执行

**改动范围**。AgentLoop 和 AgentKernel 保留调用入口。两处推进循环都已删除，执行器及条件边由 AgentWorkflow 定义。MAF Workflows 1.29.0 负责推进，在必做步骤、脚本、模型、查询、验收、准备写入和发送之间选择。每次推进前重新检查预算与授权，持久化路径先按版本认领。AgentRuntime 负责证据、模型输入、调用时限和结果校验。写入与审批规则仍在业务侧。工作流检查点和人工审批端口分别属于 P4 和 P3。

**验收要求**。一次 StepAsync 最多一次外部调用。只剩一次请求额度时，格式降级、重定向和传输错误都不能多发。提案完成后撤权，下一步不得执行查询。并发运行不共享证据或预算。审批、暂停、重启和回执丢失不得引发重复写入。返回超时、取消和存储异常时须保留原契约。

**验证经过**。最初共享执行器时，MAF 拒绝重复使用或并发使用同一工作流。用无状态执行器和并发环境后，发现调用方取消后工具仍可能执行，两个存储错误被包装。节点改为直接观察调用方令牌，向宿主传回原始存储异常。另一个回归测试重现了验收超时后仍返回 Accepted 的问题，提案和验收节点现在都会核对原截止时间。以上失败都通过原断言复测。

**运行证据**。按设计 §7.2 使用仓库配置还原和 Release 构建，0 警告、0 错误。使用独立本机 PostgreSQL 16.16，连续两次显式迁移，恢复脚本 9/9。AI 全量 948/948，含恢复 9 项和 AgentHarness 225 项。检查各项目 TRX 的总数、执行数和通过数，未跳过。模型传输使用真实客户端与合成 HTTP 响应，未向云端发送请求。报告保存在工作树 artifacts/agent-harness-postgres 和 artifacts/maf/p1 目录。

- DecisionContractTests 验证两个运行重叠时各自只查询一次，结果和决策额度独立。
- ModelBoundaryTests 验证首次提案一次实际发送、零次工具调用，重开存储并撤权后仍为零查询。格式降级及重试为同一决策、三步、三次发送。
- ClaimFailureTests 验证超时后不发布结论，提交失败仍可按原操作恢复。

保修、合同和采购示例 58/58，教育图片 290/290，架构 46/46。发布同一保修测量程序，输出目录顶层文件从 8,260,282 字节增至 12,828,908 字节。框架依赖只从 AgentHarness 引入，纯 MEAI 路径不增加 MAF。

### 保修性能验收

以 f7d9d2c 为旧实现，候选为本节所在的 P1 提交。首轮与测试并行运行，P50 和恢复分别增加约 15% 和 24%，超过上限。调换顺序后观察到基线 P50 波动至 1869 ms。两轮都存在额外磁盘负载，且当时尚未修复验收超时。最终关闭并行测试，在同一主机依次运行基线和修复后的候选版本。见[复现方法](warranty-perf.md)、[基线样本](p1-baseline.json)和[候选样本](p1-final.json)。

| 指标 | 基线 | 候选 | 变化 | 上限 |
|---|---:|---:|---:|---:|
| P50 延迟（ms） | 1163.94 | 1184.76 | +1.79% | +10% |
| P95 延迟（ms） | 1428.84 | 1429.78 | +0.07% | +15% |
| 峰值工作集（MiB） | 78.30 | 84.14 | +7.46% | +20% |
| 恢复中位耗时（ms） | 853.18 | 856.00 | +0.33% | +15% |

保修脚本每次按购买凭证、条款顺序查询并通过验收，模型请求均为零。以上数值只覆盖本地文件存储与固定保修脚本。业务控制权已交给工作流，后续阶段分别核验其他场景和 PostgreSQL 检查点。

## P2 出题与受限修复

基线 c49279d，候选为本节所在的 P2 提交。QuestionGeneration 引用 Microsoft.Agents.AI.Workflows 1.29.0。MAF 负责草拟、校验、审查、修复、重新校验和结束之间的分支。预检失败不进入图。宿主负责预算、题型规则、可修改字段、去重和最终提交。结构化输出解析失败按原预算重试，供应商格式降级仍由 MEAI 客户端处理。

**验收边界**。审查模型不能授权修改不可变字段。原实现把审查建议直接加入修复请求，四项新增用例均因意外调用修复模型失败。现在先核对候选 JSON 契约和题型禁止项，若存在不可修复的阻断问题、未知字段或受保护字段，则终止并返回 ValidationFailed。修复请求仅传递核准的阻断问题，不再转发完整审查意见。修复后仍逐字段比对并重新校验。失败结果不得提交，通过后仅由宿主提交一次。

**验证结果**。SDK 11.0.101，AI Release 构建 0 警告、0 错误。出题测试 47/47、架构测试 46/46，无跳过。覆盖预检、草拟后取消、并发预算隔离、无进展、修复次数耗尽、越权、重复题、格式降级和提交次数。格式降级首题 3 次逻辑调用、5 次 HTTP 发送，缓存能力后下一题 2 次调用、2 次发送。QuestionGeneration 和 Abstractions 两个包通过仓库 API 兼容检查。出题包的传递依赖审计未报告已知漏洞。

使用 pack-modules.ps1 为七个 AI 模块及 Threading 生成 8 个本地 1.0.0 包。validate-ai-consumption.ps1 在新缓存还原时遇到两次 OpenAI 包下载中断，NuGet 重试成功。独立宿主校验依赖图和 DLL 哈希，依赖注入和手动构造通过。未发布。工作树 artifacts/maf/p2 下保留 results、arch、api.json、pack.log 和 consume.log。

### 出题性能验收

[对照方法](question-perf.md)使用本地合成 HTTP 响应。[基线](p2-base.json)和[候选](p2-new.json)各 210 次实际发送，均无额外重试。该接口没有跨进程恢复操作。测量程序发布目录顶层文件从 7,907,184 字节增至 12,460,794 字节。

| 指标 | 基线 | 候选 | 变化 | 上限 |
|---|---:|---:|---:|---:|
| P50 延迟（ms） | 93.15 | 92.61 | −0.58% | +10% |
| P95 延迟（ms） | 94.35 | 93.98 | −0.39% | +15% |
| 峰值工作集（MiB） | 85.23 | 88.77 | +4.15% | +20% |

## P3 采购审批与结果核对

以 ac26576 为基线，沿用 P1 的包版本。MAF RequestPort 通过审批标识和摘要绑定冻结请求。等待检查点与申请同版提交，恢复后核对端口请求编号和绑定内容。宿主验证身份、版本、内容和期限。批准只更新授权。工作流将写入认领、实际发送和原操作查询分开，检查员完成查单后直接退出。

验收要求为缺失或错配的检查点不得批准，重复决定只记录一次，改价或撤权不得沿用批准，丢回执只查原单，模型不得收到未确认结果。新增两项本地快照故障测试均在报价复核前阻断。ApprovalTests、SafeWriteTests、ClaimFailureTests、InFlightControlTests、WriteRecoveryTests 和 ProcurementTests 通过。仅在隔离环境执行写操作，供应商缺少可靠查询时仍须人工核对。

按设计 §7.2 顺序还原和构建，0 警告、0 错误。独立 PostgreSQL 16 空库显式迁移两次，恢复脚本 9/9。AI 全量 958/958（含数据库 9 项），业务示例 58/58，教育图片 290/290，架构 46/46，无跳过。报告目录为 artifacts/maf/p3，独立恢复报告为 artifacts/agent-harness-postgres/recovery-f1c10415628643c4b2c4dc46f0781b80.trx。

按[复测方法](procurement-perf.md)比较[基线](p3-base.json)与[候选](p3-new.json)。每轮模型物理发送 0 次，供应商收到一次下单，确认一笔金额为 480 的订单。

| 指标 | 基线 | 候选 | 变化 | 上限 |
|---|---:|---:|---:|---:|
| P50 延迟（ms） | 3046.72 | 3105.90 | +1.94% | +10% |
| P95 延迟（ms） | 3599.77 | 3570.87 | −0.80% | +15% |
| 恢复中位数（ms） | 433.27 | 450.52 | +3.98% | +15% |
| 峰值工作集（MiB） | 86.96 | 98.25 | +12.98% | +20% |

## P4 运行恢复

基线 51ffb4e，依赖同 P3。显式迁移为 runs 增加 workflow_version 和 checkpoint。StoredRun 的构造契约同步更新。PostgreSQL 用一条语句，本地用同目录文件替换，按工作流定义及业务版本提交快照、检查点和事件。两者都无需额外的检查点服务。旧格式不导入，未知定义在反序列化和外部调用前停止。切换步骤见 [AI README](../../../MS.Microservice.AI/README.md)。

MAF 恢复挂起的 RequestPort 及待处理消息。没有待回复消息的单步图到达结束节点后，下一轮重新读取已提交业务事实。未完成的执行先验证归属并核对外部效果，禁止在任意执行器中间重放。暂停保留审批检查点，取消和决定清除检查点。运行键和审计仍按原规则保留。

验收覆盖空库迁移两次、跨进程等待审批、暂停和取消、并发认领、未发送中断、丢回执、事件冲突回滚、过期清理和定义不匹配。新增两项本地版本测试及两项 PostgreSQL 测试。故意占用审批决定的事件版本后，快照和检查点均保持原值，未下单。按设计 §7.2 顺序构建无警告或错误，独立数据库恢复 11/11，AI 962/962（含数据库），业务示例 58/58，教育图片 290/290，架构 46/46。无跳过。报告在 artifacts/maf/p4 和 artifacts/agent-harness-postgres/recovery-38df5af937f44da5a8a76b24fd34c203.trx。

按[采购方法](procurement-perf.md)分别发布到 artifacts/maf/p4/base 和 new。[基线](p4-base.json)与[候选](p4-new.json)每轮均无模型发送，原操作确认一笔 480 的订单，仅一次提交。以下只衡量本地存储，数据库使用故障测试验证。

| 指标 | 基线 | 候选 | 变化 | 上限 |
|---|---:|---:|---:|---:|
| P50 延迟（ms） | 3164.88 | 3150.91 | −0.44% | +10% |
| P95 延迟（ms） | 3401.12 | 3867.12 | +13.70% | +15% |
| 恢复中位数（ms） | 491.72 | 461.07 | −6.23% | +15% |
| 峰值工作集（MiB） | 96.06 | 96.83 | +0.80% | +20% |
