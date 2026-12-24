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
