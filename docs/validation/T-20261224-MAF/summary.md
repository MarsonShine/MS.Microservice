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
