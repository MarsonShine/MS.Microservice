# MEAI 与 OpenAI SDK 验收

## P2.1　按可观察行为判定

2026-12-24。生产基线 `699a83d`，本阶段只改测试和文档。Windows、.NET SDK 11.0.101、Release、net11.0。使用 `OpenAI 2.15.0` 和 `Microsoft.Extensions.AI.OpenAI 11.0.1`，合成消息、假凭据及本地处理器。没有云端请求。[P2 原记录](../T-20261224-MEAI/summary.md)保留当时的候选和结论。

### 如何解释 P2 的 13 个流式失败

以 `p2/sdk4.log` 中 [ChatProtocolTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests/ChatProtocolTests.cs) 的 S 组数据行为单位。分类不改变历史结果。

| 场景 | 行数 | 复核结论 |
|---|---:|---|
| S01/S05 分片和尾部用量 | 1 | 旧断言要求恰好两条更新。正常的独立用量帧也要接受。现在检查顺序拼接的文字、结束原因、用量、路由信息和一次成本报告 |
| S02 两种完成依据 | 2 | 仅 DONE 及 EOF 前无空行的 length 样本缺少可见终态。项目承诺接受这两种输入，保留回归 |
| S03/S04/S05 截断和错误 | 7 | 空流、心跳、部分文本、无效 choice、顶层错误、choice 错误和 error 结束原因均须失败。错误分类、请求号、不重放仍为必要条件 |
| S05 JSON 破损 | 1 | 精确匹配异常类型排除了合法的 JsonException 子类。允许子类，仍要求失败且无重试 |
| S06/T04 取消和超时 | 2 | 旧测试等待特定读取重载进入，未证明实际的网络行为。现在先交付首段再阻塞，覆盖两种异步读取入口，检查取消、超时、释放和后续调用 |
| 合计 | 13 | 2 项断言过严，2 项等待点未就绪，9 项涉及完成或故障处理。最后一组需逐条验证接入方案 |

### 25 个场景的执行入口

详细期望见[协议矩阵](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#protocol)。各项在各自支持的端点上执行，不将 SDK 特征测试通过当成生产替换通过。

| 编号 | 端点和测试 | 检查内容 |
|---|---|---|
| C01～C05 | OpenAI · ChatProtocolTests、SdkChatParityTests | 路由、消息、精度、严格 Schema、无效输入零发送、单一输出上限。普通请求允许省略等价的 stream=false |
| C06～C08 | OpenAI · ChatProtocolTests、OpenAIChatProviderTests | 缺失与矛盾用量、溢出、两种 ID、200 中的错误、非成功状态及重试分类 |
| S01～S05 | OpenAI · ChatProtocolTests、OpenAIChatProviderTests、SdkChatParityTests | 分片文本、尾部用量、仅 DONE 与空流、截断和错误。原生和 MEAI 使用同一输入，另核验生产端点 |
| S06 | OpenAI 和共享传输 · ChatProtocolTests、AIResponseBudgetTests、AIConcurrencyLeaseTests | 首段、取消、超时、提前结束与清理异常 |
| R01～R05 | Azure Responses · AzureResponsesChatTests | 完整输入、格式、增量和终态、拒答及错误。仅 DONE 为失败 |
| T01～T03 | Chat 和共享传输 · ChatProtocolTests、AIHttpExecutionTests、AIResponseBudgetTests | 每次发送、重试、字节及字符预算 |
| T04～T05 | 宿主 · AIProviderConcurrencyTests、AIProductionPipelineTests、ChatProtocolTests | 跨能力并发、限流熔断、输入隔离和一次报告 |
| T06 | Agent · ModelBoundaryTests、ChatProtocolTests | 307、发送证据、未知用量和预算，不得隐式重发 |

仓库生产调用点未发现依赖 OpenAI 固定更新数量的业务消费者。`RoutingAIChatClient` 按更新读取 `UsageContent`，`AIProductionPipeline` 在枚举结束或释放时报告。外部应用未逐个验证，保留 README 已承诺的完成信号、场景精度和异常分类。

### 验证方法与结果

按[规划中的 Release 命令](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#verification)构建。使用专用临时库，先执行 `build/test-agent-harness-postgres.ps1`，再执行 AI 全量。以下路径相对于本地 `artifacts/meai-20261224/p21/`。日志、程序集和测试库不入库。

- 仅在隔离输出中对共享基类的副本注入六种缺陷。把断流判为成功、重复输出、隐式重发、无用量返回零、反转 strict、漏发 JSON 模式上限。17 个选定样本中 13 个按预期失败，4 个不受影响。见 `faults/test.log`。还原正常构建后核对生产与测试目录中的 Core DLL 一致，且与故障版本不同。
- `contracts/` 的 OpenAI 测试通过 106/106。ChatProtocolTests 按测试名首个编号分组，C 27 项、S 14 项、T 18 项，另有 8 项 SDK 特征对照。首段之后取消和超时均释放名额。新增 429 握手重试和结束原因之后的错误，后者只能报告失败。
- 环境限制单列。沙箱 NuGet TLS 失败、VSTest 无法连接 testhost，改用宿主还原及运行。Docker 未启动，使用仅监听本机的隔离 PostgreSQL。没有修改公共 API、发布版本、固定 API 基线或生产实现。
- Release 构建无警告和错误。PostgreSQL 17.12 连续迁移两次后恢复 9/9（保留在 `recovery-final.log`）。随后 AI 全量 549/549，含恢复 9 项，无跳过，见 `final/`。改动测试的格式检查通过，见 `format.log`。
