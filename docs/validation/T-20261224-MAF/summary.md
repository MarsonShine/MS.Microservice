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
