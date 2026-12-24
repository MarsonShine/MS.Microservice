# Microsoft.Extensions.AI 分阶段验收

## P0　冻结行为和调用方

2026-12-24。源码基线 `effe9711b584808334daa8154792fde7a5cb4c79`，Windows .NET SDK 11.0.101，Release / net11.0。对照的生产源码和依赖没有变更。协议数据只使用合成消息、离线处理器和测试凭据。以下路径相对仓库根下的 `artifacts/meai-20261224/`，二进制、日志和 TRX 不入库。

| 范围 | 预期 | 实测 |
|---|---|---|
| 原版及新增回归 | 原有测试通过，数据库用例必须执行 | 原版常规 453 项通过。PostgreSQL 17.9 独立实例连续迁移两次，恢复 9/9。新增 65 项，最终全量 527/527，零跳过，见 `p0/all/` |
| C01～C06 | 请求字段按键、数组按序，数值和实际模型不丢失 | [ChatProtocolTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests/ChatProtocolTests.cs) 检查 POST、地址、认证匹配、路由头、完整 JSON、文字、终止原因、用量、释放和次数。温度 1.99999999 原样发送，响应头 req-7 优先，无头时取 resp-9 |
| C07～C08 | 200 内嵌错误和非成功状态都不伪造答案 | 200 内嵌错误不重试。缺失 choice 为 ResponseInvalid。400 格式能力、一般 400、401/403、429、5xx、内容安全按原分类区分 |
| S01～S06 | 流中已读文字不重发，只有明确完成才交付终态 | 每次读 1 字节的 UTF-8、BOM、CRLF 和无尾换行样本返回“好”一次、stop 一次、2/1/3。仅 DONE 成功，只有 length 后 EOF 成功。截断或错误帧无终块。取消及超时分开捕获，随后可复用名额 |
| R01～R05 | Azure Responses 的终态和请求字段独立校验 | [AzureResponsesChatTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.Azure.Tests/AzureResponsesChatTests.cs) 21/21。仅 DONE 失败。有增量不重放终态全文，缺失增量补发一次，事件多行累计超限拒绝 |
| T01～T06 | 重试、预算、名额、治理和 Agent 发送证据保持一致 | 429 后成功发 2 次，持续 503 发 3 次，取消不重试。真实字节、行限额、等待者取消、提早退出和报告器故障由协议测试及 Core.Tests 覆盖。ModelBoundaryTests 核对重定向、断连和最后一次预算，最多 1 次发送 |
| 反向验证 | 人为缺陷必须使相应用例失败 | 只在测试编译时去掉 strict 两项、额外调用一次、复制首块、删除唯一 DONE，精确触发 5 个失败，见 `p0/mutations/`。还原后重新构建并复测 |
| 七包与调用方 | API、源码、旧二进制分开验证 | Abstractions、Core、OpenAI、Azure、DeepSeek、Qwen、QuestionGeneration 分别对照，7/7 通过。依赖图一致。旧程序重新编译和原 DLL 均成功，逐个输出的版本与 MVID 一致，见 `p0/rebuilt.log`、`p0/binary.log` |

**原有行为差异**　Schema 空名或非对象由工厂先抛 `ArgumentException`，其他无效请求由路由抛 `AIConfigurationException`。两者均零发送。普通响应缺用量得到零值，流式缺用量为空，合计冲突保留原值。旧 Chat Completions 的计数超出 Int32、SSE JSON 破损均抛 `JsonException`。这些事实单独记录，避免把 SDK 默认行为当作基线。

**复现**　按[设计中的命令](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#verification)执行。P0 的控制台项目位于该阶段提交的 `MS.Microservice.AI/test/Compatibility/`，用新建空目录作为唯一运行参数。保存其 DLL 后，另行编译相同源码，再把保存的 DLL 放入候选输出目录，使用候选依赖和运行时配置运行。原 DLL 的 SHA-256 为 `AE0DD27D3BD48BE0AE1EBCE1765D126101DE0CE2C42042F40D43EFF2C3A9FEC2`，载入的 AI 程序集版本均为 1.0.0.0。包用 `dotnet pack -c Release --no-build --no-restore`，分别指定 `1.0.0-baseline` 与 `1.0.0-p0`，按仓库脚本开启 PackageValidation、RunApiCompat 及参数名规则，并将每个包的 PackageValidationBaselinePath 指向其基线包。依赖图由 `dotnet list MS.Microservice.AI/MS.Microservice.AI.slnx package --include-transitive --no-restore --format json` 导出。

**环境说明**　首次还原、构建和沙箱 VSTest 进程分别遇到 TLS、文件读取和进程提前退出问题。已在宿主还原和测试，构建使用 `-m:1 -nr:false -p:UseSharedCompilation=false -p:CleanFile=Meai.FileListAbsolute.txt`，避免先前中间文件读取失败。失败记录单独保留，不计入通过结果。

## P1　直接切换到 IChatClient

**决定**　按追加要求取消兼容期，P0 提交 `4a3cfdb` 是旧版调用方和传输对照。生产代码只注册一个 `IChatClient`，既有宿主注册优先。回退须整组还原 P0 的调用方与依赖。没有开关、旧调用转接层或向两个实现重复发送的路径。

- 移除 `IAIChatClient`、`AIChatRequest`、`AIChatMessage`、`AIChatResponse`、`AIChatStreamChunk`、`AIChatResponseFormat`、`AIChatResponseFormatKind`。使用标准消息、格式、响应、流式更新、结束原因和用量。
- [AIChatOptions](../../../MS.Microservice.AI/src/MS.Microservice.AI.Abstractions/AIChatOptions.cs) 只补充场景、供应商、请求号、超时和 Strict。路由在发送前验证并复制消息和选项，拒绝工具和不可无损映射的内容。采用 `Microsoft.Extensions.AI.Abstractions 11.0.1`，七包涉及的 Chat 公共签名直接引用标准类型。Core 没有 OpenAI SDK 依赖。
- [IAIChatProvider](../../../MS.Microservice.AI/src/MS.Microservice.AI.Abstractions/IAIChatProvider.cs) 仍接收已解析的模型。Agent 网关在调用前把重试上限固定为零，独立判断实际发送、用量和结算。普通路由通过原治理管线。媒体仍与它共用名额和成本记录。出题、示例与基准仅迁移受接口删除影响的调用点。
- [主 README](../../../MS.Microservice.AI/README.md#chat-api-migration) 给出调用方法。新客户端采样值为单精度。0.3f 发送为 0.3，原 1.99999999 在单精度会变成 2 并被拒绝。需要这个精度时用场景配置，已验证实际发送为 1.99999999。标准响应缺用量时保留 null，流式用量见 `UsageContent`。具名 Schema 和非对象校验统一在发送前进行。正文 ID 与请求跟踪号分别验证。

| 检查 | 实际结果 |
|---|---|
| 构建与协议 | Release 零警告、零错误。AI 全量 533/533，含 PostgreSQL 9 项。沿用 P0 的 HTTP 断言，标准流检查文本、结束原因和用量。断流、200 内嵌错误和预算超限的失败语义保持。见 `p1/final/` |
| 治理与隔离 | 取消前零发送。并发排队期间修改消息和模型不影响已提交请求。429 后成功物理发送 2 次，持续 503 发送 3 次，分别只报告 1 次。报告器抛错不改变结果，限流或熔断后零新增发送 |
| 仓库调用方 | 教育图片 290/290，Agent 示例 58/58，架构 46/46。Azure Lab 与 AI 基准项目编译通过，未调用真实云服务 |
| API 对照 | **旧版不兼容**。Abstractions 的 7 个类型及 Provider、模型解析接口，Core 的路由和模型解析方法，QuestionGeneration 的构造函数发生变化。Azure、DeepSeek、OpenAI、Qwen 4 包 API 对照通过。逐项原始结果见 `p1/pack-p1-*.log`，未关闭兼容检查或隐藏差异 |
| 旧程序 | 原源码因已删类型和接口出现 CS0246、CS0535。原 DLL 载入新包时因缺少 AIChatResponse 抛出 TypeLoadException。将调用方改用标准接口后，手动构造、DI 和自定义 Provider 运行通过。见 `p1/legacy-check/`。发布前需安排破坏性版本升级，不能作为二进制兼容更新覆盖旧应用 |
| 代码与依赖 | 仅统计 `MS.Microservice.AI/src` 下受 Git 管理的 C#，按实际行分割，包含空行和注释。146 个文件、13,674 行变为 143 个文件、13,498 行，净减 176 行。剔除空行和整行 `//` 注释后从 10,837 到 10,761 行。Core 的依赖图仅增加标准抽象，见 `p1/graph.json` |

## P2　决定保留哪一层

2026-12-24，基于 P1 `e9251026f88d5650aee417926d0c5b93b00aa6e9`。P2 代码与本节在同一次提交中交付。沿用 P0 的 .NET 环境、合成数据和隔离数据库，全部 HTTP 断言在本地完成。没有使用真实服务、账户或计费请求。

**结论**　继续使用标准 `IChatClient`。OpenAI 的普通和流式 Chat Completions 共用一条 HTTP 实现。SDK 候选未达到上线条件，暂不把改造扩到 P3。

- 普通响应可以通过这批 C 组样本，但须在 SDK 之前检查原始 JSON，再让 SDK 解析一遍。还需要修正请求字段，不能直接删掉共享协议代码。
- 流式响应存在信息损失。只收到 `[DONE]` 与空流都得到零个更新。相同文本后，明确完成与连接截断也会给出相同的文本更新。把枚举结束视为正常完成会让截断内容冒充完整答案。仅检查 `FinishReason` 则会拒绝合法的 `[DONE]`。
- 保留的 [SDK 对照测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests/SdkChatParityTests.cs) 只在测试项目运行。生产没有旧 API 转接、双注册、重试后换实现或 SDK 开关。

### 候选验证

测试宿主用真实的 `OpenAI.Chat.ChatClient.AsIChatClient()`，固定 `Microsoft.Extensions.AI.OpenAI 11.0.1` 和 `OpenAI 2.15.0`。使用相同命名客户端及合成传输，禁用 SDK 重试，普通请求的重试由 `AIHttpExecution` 执行。每个候选单独编译，替换整个 OpenAI Chat Provider 后运行同一批测试。对照包含 Core 和媒体等未迁移路径，不能将总通过率当作 SDK 的协议兼容率。

| 运行 | 改动 | C 组 | S 组 | T 组 | Agent 模型边界 | 所选测试合计 |
|---|---|---:|---:|---:|---:|---:|
| `p2/sdk1/` | 命名传输、并发、HTTP 错误翻译及字节上限，基础字段映射 | 12/27 | 0/13 | 12/16 | 32/40 | 186/248 |
| `p2/sdk2/` | 修正请求并预检成功响应，仍显式发送文本格式 | 26/27 | 0/13 | 12/16 | 34/40 | 207/248 |
| `p2/sdk3/` | 文本请求省略 `response_format` | 27/27 | 0/13 | 12/16 | 40/40 | 214/248 |
| `p2/sdk4/` | 增加发送中取消和真实 HTTP 处理器重定向测试，关闭自动跳转 | 27/27 | 0/13 | 13/17 | 41/41 | 216/250 |
| `p2/final/` | 选定的标准入口与精简后的共享传输 | 27/27 | 13/13 | 17/17 | 41/41 | AI 全量 546/546 |

C、S、T 按 [ChatProtocolTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests/ChatProtocolTests.cs) 中测试名的首个编号分组，每个数据行只计一次。SDK4 的 34 个失败中，13 个在 S 组，4 个在 T 组，另有 9 个 OpenAI 用例和 8 个 Core 用例。全部涉及流。最终 546 项另含 7 个 SDK 特征测试。特征测试通过表示复现了这些差异。候选代码和 TRX 留在本地 `p2/sdk*-provider.cs`、`p2/sdk*/`，汇总见 `p2/grouped.json`。未经修正的 SDK 结果见 `p2/probe.log`。

### 协议及故障判定

| 场景 | 候选观测 | 生产验收 |
|---|---|---|
| C01～C05 路由和请求 | 路径和 Bearer 可正确设置，具名 Schema 的 `strict` 两种值可传递。原生选项将 128 写入 `max_completion_tokens`，普通请求省略 `stream=false`，显式文本还会写出格式对象。通过 `JsonPatch` 可以修正字段及 1.99999999，使用了带 `SCME0001` 标记的实验 API | **PASS**。每个有效样本仅一次 POST。消息按序，文本省略格式，JSON 和 Schema 逐字段一致。OpenAI 用 `max_tokens`，Azure 按原部署配置二选一。无效请求零发送 |
| C06 用量、正文及头部 ID | 有效响应可读出实际模型和用量。溢出时原始 SDK 抛出不同异常。候选须检查原始计数 | **PASS**。实际模型 `actual`，正文 `resp-9` 与请求号 `req-7` 分开。2/1/3、合计冲突 8、缺失用量及溢出分开断言。旧普通入口缺失用量为零，标准入口保留 null |
| C07～C08 错误 | HTTP 200 内嵌错误与答案同时出现时，原生 SDK 可能返回 `partial`。候选在解析前检查顶层和首个 choice 的错误、结束原因、空选择及异常状态。非成功状态仍需自行翻译 | **PASS**。内嵌错误仅一次请求，保留状态 200 和请求号，抛出不可重试的 `ProviderUnavailable`。无有效 choice 为 `ResponseInvalid`。400 格式不支持、参数错误、内容拦截、401/403、429 与 5xx 分类不变 |
| S01～S05 结束、差错和用量 | SDK 可能把结束原因重复附在用量更新上。枚举结果无法区分仅 DONE 与空流。已发文字后的错误帧也可能被忽略 | **PASS**。分片 UTF-8 样本只交付一次“好”，随后一个含 stop 和 2/1/3 的终块。仅 DONE 或仅 length 可结束。仅文本后断流失败，错误帧不交付正文，均无成功终块或重放 |
| S06、T04 取消及回收 | 候选在部分停滞读取样本上没有进入测试流的等待读取点。不能据此声称真实网络下一定超时 | **PASS**。主动取消、调用超时和提前终止分别验收。释放异常单独发生时可观察，与上游错误同时发生时保留原错误。失败后下一次请求可以取得并发名额 |
| T01、T05 发送及治理 | 将 SDK 重试设为 0 后，外层重试可控制普通调用的物理发送数 | **PASS**。429 再成功 2 次，持续 503 共 3 次。调用前取消 0 次，发送中取消 1 次。触发限流或熔断后新增 0 次，报告器抛错不改变成功结果 |
| T02～T03 正文及行长 | 包装传输可以在 SDK 读取前执行成功和错误正文预算。仅靠 SDK 更新无法提前限制注释、空白或数据行 | **PASS**。按实际字节和解码后字符分别检查，边界值通过，多 1 即拒绝。超限后不重放已读文本 |
| T06 Agent 发送 | 默认 HTTP 处理器收到 307 会再发一次，SDK 的零重试选项控制不到这一层。原实现和 SDK 均实测 2 次 | **PASS**。用 `SocketsHttpHandler.ConnectCallback` 在连接层注入 307，每次响应后关闭连接。修正后两条测试路径各只有一次连接、一次已发送计费记录和一次缺用量记录。自定义处理器仍由宿主负责 |
| R01～R05 Azure Responses | 未迁移，未以 Chat Completions 的结果替代 | **PASS**。独立测试 21/21，维持必须收到协议终态的规则。只有 DONE 仍失败 |

[OpenAI 注册](../../../MS.Microservice.AI/src/MS.Microservice.AI.OpenAI/OpenAIBuilderExtensions.cs) 在默认命名客户端上关闭重定向，OpenAI 媒体也使用同一配置。示例移除重复设置。原来的自定义终端处理器绕过了真正执行重定向的 HTTP 层，新增 [Agent 回归](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs) 在连接层复现并锁定差异。见 `p2/direct-check-red/` 和 `p2/sdk3-check-red/`。

另一个缺口出在响应释放。原来的 `using` 在处理失败时仍会抛出释放异常，掩盖已发生的异常。共享发送逻辑现在只在流式握手成功时移交响应，其他情况就地释放。普通与流式分别注入 200 内嵌错误和 503，再叠加释放失败。修复前 4 项均收到错误的 `InvalidOperationException`，修复后均保留原来的供应商异常和状态。单独释放失败的行为保持，见 [AIConcurrencyLeaseTests](../../../MS.Microservice.AI/test/MS.Microservice.AI.Core.Tests/AIConcurrencyLeaseTests.cs)、`p2/cleanup-all-red/` 和 `p2/final/`。

### 实际精简效果

沿用 P0 的物理行口径。只统计模块内的 C# 源文件。剔除空行及整行 `//` 的计数单列，避免把排版变化都算成逻辑减少。测试目录含各阶段当时在树中的测试调用程序。

| 指标 | 原始 `effe971` | P0 `4a3cfdb` | P1 `e925102` | P2 |
|---|---:|---:|---:|---:|
| 生产项目数 | 12 | 12 | 12 | 12 |
| 生产 C# 文件数 | 146 | 146 | 143 | 143 |
| 生产物理行 | 13,674 | 13,674 | 13,498 | 13,326 |
| 剔除空行及整行注释 | 10,837 | 10,837 | 10,761 | 10,621 |
| 共享 Chat Completions 基类行数 | 676 | 676 | 664 | 483 |
| 基类内具名协议类型数 | 10 | 10 | 10 | 4 |
| 测试 C# 文件数 | 55 | 57 | 56 | 57 |
| 测试物理行 | 11,176 | 11,938 | 11,984 | 12,201 |

- 从原始版本到 P2，生产 C# 新增 521 行、删除 869 行，净减 **348 行（2.54%）**。剔除空行和整行注释后净减 **216 行（1.99%）**。对比原始版本，测试增加 1,025 行。设计文档、仓库其他模块、示例和运行产物均不计入生产收益。
- P1 直接替换 Chat 公共契约，净减 176 行。P2 新增 146 行、删除 318 行，净减 172 行。P2 的净变化来自 Core −181、Azure −7、OpenAI +16。Azure 只把上限字段选择并入原有的部署解析，没有迁移 Azure SDK 或 Responses。
- [共享协议](../../../MS.Microservice.AI/src/MS.Microservice.AI.Core/OpenAICompatibleChatProviderBase.cs) 去掉 5 个请求类型，用标准消息、格式和已解析选项直接构造匿名 JSON 对象。名称由 `SnakeCaseLower` 生成，Schema 仍按输入的 `JsonElement` 发送。响应把普通消息和流式增量的两个正文结构合并为一个，保留信封、choice、正文和用量。统计不含编译器生成的匿名类型。另删除一个管理 HTTP 响应的流式包装。
- 共享基类仍供 OpenAI、DeepSeek、Qwen 和 Azure Chat Completions 使用。仅替换 OpenAI 无法删除它。原 OpenAI 子类 24 行，首轮 SDK 候选 157 行，修正后 227 行，单文件多 203 行，流式仍未通过。这个差额来自候选本身，尚未计入完整的流式预处理和可观测性。
- P2 的 12 个生产项目依赖图与 P1 一致。SDK 候选让 OpenAI 项目的 NuGet 包数由 9 增至 13。额外的适配包、OpenAI、`System.ClientModel 1.16.0`、`System.Memory.Data 10.0.10` 只保留在测试图。生产没有新增 SDK 包、临时兼容代码或兼容项目。见 `p2/metrics-*.json`、`p2/tests-*.json`、`p2/sdk4-graph.json` 和 `p2/graph.json`。

### 发布和验收边界

| 检查 | 结论 |
|---|---|
| AI 解决方案 | **PASS**。Release 0 警告、0 错误，546 项全部通过。PostgreSQL 9 项实际执行。[仓库脚本](../../../build/test-agent-harness-postgres.ps1) 另行连续两次迁移后，9/9 通过。见 `p2/final/` 和 `p2/final-pg.log` |
| 仓库调用方 | **PASS**。教育图片 290/290，Agent 示例 58/58，架构 46/46。Azure Lab 与 AI 基准项目均编译通过 |
| P2 对 P1 | **PASS**。七包 API 对照 7/7，NuGet 包内 DLL 与测试所用的 Release 输出逐字节一致。未经重新编译的 P1 调用程序直接加载 P2 包，手动构造、DI 与自定义 Provider 均正常。见 `p2/pack-p2-*.log`、`p2/package-check.json`、`p2/p1-binary.log` |
| P1 的注册调用 | **PASS**。用 P1 编译独立调用程序，以扩展调用和静态调用各执行一次 `AddOpenAI()`。同一程序加载 P1 和 P2 时，聊天客户端、聊天及四项媒体 Provider 均只有一份注册。默认处理器的自动跳转从开启变为关闭。见 `p2/reg-p1.log`、`p2/reg-p2.log` |
| 迁移前调用方 | **不兼容**。独立目录中只放 P0 原调用程序和 P2 依赖，按原程序集文件名启动。程序因缺少 `AIChatResponse` 抛出 `TypeLoadException`。见 `p2/p0-isolated.log`。同目录改名启动的首次结果因依赖清单选中了同名 P1 程序而作废 |
| 固定历史 API 门禁 | **FAIL**。以 [固定基线](../../../build/api-baseline.json) `3a48c1b` 执行 `build/validate-api-compatibility.ps1 -Modules MS.Microservice.AI.Core`，在 Abstractions 依赖包停止。CP0001 共 7 个类型，CP0002 和 CP0006 各 3 个接口成员。门禁未继续检查其余包。见 `p2/ci-api.log`。没有更改基线或抑制诊断 |
| 构建布局和检查器自检 | **PASS**。Docker 构建图 18 个项目符合布局。自检确认相同和新增 API 通过，删除成员触发 CP0002。见 `p2/layout.log` 和 `p2/ci-self-test.json` |
| 根解决方案 | **构建 PASS，测试 FAIL**。138 个项目还原成功，Release 构建 0 警告、0 错误。全仓带覆盖率复测，55 个测试程序集共 4,303 项通过、13 项失败、160 项跳过。其中 AI 546 项全通过。见 `p2/root-local-summary.json` |
| 差异检查 | **PASS**。本次 AI 和样例 C# 通过 `dotnet format whitespace --verify-no-changes`。临时候选的生产项目文件和 Provider 已逐字节对照 P1，发布项目没有 SDK 引用 |
| NuGet 审计 | `dotnet list MS.Microservice.slnx package --vulnerable --include-transitive --no-restore` 检查 138 个项目。AI 项目未列出告警。仓库的 StringSyntax.Analyzers 项目报告 `System.Text.Json 7.0.3`，详见 `p2/root-vulnerable.json`。本次未调整该项目 |

**全仓失败范围**　首轮使用默认临时目录，3,703 项通过、613 项失败、160 项跳过，多项测试无法写入系统临时目录。复测只修改测试进程的 `TEMP` 和 `TMP`，使用工作区下的可写目录，没有放宽超时、关闭浏览器沙箱或更改证书信任。两轮沿用同一 Release 构建和覆盖率配置，见 `p2/root-tests/`、`p2/root-local/`。

- 文档渲染项目的 10 项 HTML 用例遇到超时。缩短临时路径并单独复测 Unicode 分页用例仍在 30 秒超时，见 `p2/html-short/`。
- 通知项目的 3 项 SMTP 用例在 Windows 载入临时 PKCS#12 测试证书时被拒绝访问。在隔离临时目录与进程应用数据目录中独立复测，仍有 3 项失败，见 `p2/smtp-local/`。
- 两个项目相对 `effe971` 的源码未变化，还原图均无 AI、MEAI 和 OpenAI 依赖。没有改动这些项目。跳过项没有计入通过数。未执行独立的消息容器集成、容器冒烟或外部发布流程。

**升级与发布**　`Abstractions`、`Core` 和 `QuestionGeneration` 的旧调用方需迁移。建议七个关联包按一次破坏性主版本升级协调发布。宿主解析 `IChatClient`，更新自定义 `IAIChatProvider` 与 `IAIModelResolver` 的签名，更新出题客户端构造函数，重编译所有相关应用。不要只替换运行目录中的 DLL。发布前按[基线审查规则](../../components/api-compatibility.md)单独审查 API 基线和版本策略。P2 的协议验收通过不表示旧版 API 门禁通过。本轮未调整发行版本、发布 NuGet 包或推送提交。

**下次评估条件**　只有 SDK 能无损表达请求字段、在解析前控制预算、保留 HTTP 200 中的失败事实，并能区分明确结束和截断，才值得重新跑完整矩阵。普通和流式仍分别决策。估算时先扣除其他供应商仍在使用的共享代码，计入传输适配、错误翻译和治理代码。没有可删除的重复实现时，不建议仅为了更换 SDK 扩展到其他端点。

**复测**　先按[设计中的命令](../../../MS.Microservice.AI/docs/microsoft-extensions-ai-migration.md#verification)还原和构建，再从仓库根目录运行下列离线测试。第一个命令复现固定 SDK 版本的重要差异（7/7）。第二个排除这组对照，检查生产协议、预算和 Agent 边界（182/182）。分别见 `p2/sdk-selection/`、`p2/protocol-selection/`。完整临时候选未随生产项目保留。测试用的 PostgreSQL 另按[恢复说明](../../../MS.Microservice.AI/README.md#验证数据库恢复)准备。

```powershell
$ai = 'MS.Microservice.AI/MS.Microservice.AI.slnx'
dotnet test $ai -c Release --no-build --filter 'FullyQualifiedName~SdkParity_'
dotnet test $ai -c Release --no-build --filter 'FullyQualifiedName!~SdkParity_&(FullyQualifiedName~ChatProtocolTests|FullyQualifiedName~OpenAIChatProviderTests|FullyQualifiedName~AIResponseBudgetTests|FullyQualifiedName~AIConcurrencyLeaseTests|FullyQualifiedName~ModelBoundaryTests|FullyQualifiedName~AzureResponsesChatTests)'
```
