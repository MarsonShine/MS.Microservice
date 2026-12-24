# AI 模块的设计思路

聊天入口使用 Microsoft.Extensions.AI 的 `IChatClient`。参见 [Microsoft.Extensions.AI 分阶段改造设计](microsoft-extensions-ai-migration.md)。其中列出了现有接口的兼容要求、各供应商的协议验收用例和删除旧实现的条件。

## 为什么区分 Abstractions、Core 和 Provider

业务应表达“聊天、语音、图像”等能力，而不是请求某个 SDK 的私有对象。
Abstractions 定义中立输入输出；Core 解析模型配置并组织策略；Provider 处理端点与数据格式差异。
这让业务可以替换 Provider，但不意味着所有模型能力相同：不支持的能力必须明确失败，不能静默降级。

Core 不是新的业务 Domain。它是 AI 调用基础设施。
QuestionGeneration 则在中立模型客户端之上组织生成、检查、修复与预算，是可选的上层 Harness。

## Azure 的资源与模型部署

使用 `AzureCloud.CHAT` 时，每个模型键直接引用本组资源和部署。直接指定模型的业务可以使用这个键发起调用。需要按业务场景配置默认参数时，Core 场景仍可引用同一个键。选定部署后，Azure 聊天适配器根据 `Api` 构建 Responses 或 Chat Completions 请求。Responses 每次发送完整消息并设置 `store: false`，从终止事件取得完成状态和用量。

`AzureCloud.TTS` 指向 Speech 资源。Speech 适配器负责区域终结点、订阅密钥头和 SSML，复用通用并发、超时、重试和响应预算。Azure OpenAI 的语音部署仍可通过它的模型别名调用。

`AzureCloud.IMAGE` 为图像生成和编辑提供一组资源与部署映射。部署级 API 将部署名写入路径，资源级 v1 API 将其写入请求体。两者复用图像响应解析和执行策略。

`AI:Providers:Azure` 仍支持按能力配置候选列表，按顺序选择首个启用且所属资源也启用的部署。`AzureCloud` 和候选列表在启动时校验。要调整路由，修改配置后重启宿主。每次调用及其重试使用同一目标。[Azure 配置](azure.md)

## 为什么共享执行策略，不合并所有解析

Chat 与 Media 遇到超时、限流、网络故障时需要一致的重试规则，
因此共用 [AIHttpExecution](../src/MS.Microservice.AI.Core/AIHttpExecution.cs) 和错误翻译。
每次尝试都新建 HTTP 请求。四个 Provider 的 Chat Completions 都只让 SDK 序列化一次，重试时用同一份请求字节重新创建正文。

流式 Chat 已经交付的文本不能收回，所以收到部分输出后不能自动重试整段响应。
它保留独立的流解析、整个流的截止时间和完成标记检查。媒体响应则有二进制、URL 等不同结构。

调用方取消不代表 Provider 不可用，必须先识别调用方取消，再判断超时重试。
成本报告失败也不应把成功响应改为失败；
[AIProductionPipeline](../src/MS.Microservice.AI.Core/AIProductionPipeline.cs)将观测失败与模型调用结果分开。
报告器是尽力而为的观测扩展，不是事务性计费账本。

## Provider 如何调用 Chat Completions

[OpenAIChatProvider](../src/MS.Microservice.AI.OpenAI/OpenAIChatProvider.cs)、[DeepSeekChatProvider](../src/MS.Microservice.AI.DeepSeek/DeepSeekChatProvider.cs) 和 [QwenChatProvider](../src/MS.Microservice.AI.Qwen/QwenChatProvider.cs) 通过 [BearerChatProvider](../src/Shared/BearerChatProvider.cs) 使用各自的端点、凭据和已解析的模型。[AzureChatProvider](../src/MS.Microservice.AI.Azure/AzureChatProvider.cs) 只选择一次部署。它通过 [AzureResponses](../src/MS.Microservice.AI.Azure/AzureResponses.cs) 将 Responses 请求交给 `ResponsesClient.AsIChatClient()`，把 Chat Completions 的资源地址、部署名、资源密钥和输出上限字段交给 [OpenAIChatCompletions](../src/Shared/OpenAIChat/OpenAIChatCompletions.cs)。两个协议共用 [SDK 传输层](../src/Shared/OpenAIChat/OpenAITransport.cs)，同一次请求的重试不会重新选部署。Responses 必须检查原生终态，避免将断流当作成功或重复交付完整文本。

这些 Provider 项目编译同一份内部源码，各自引用 OpenAI SDK 和 MEAI 适配包。宿主只需安装所用的 Provider。Core 负责执行策略，无需引用供应商 SDK。每次调用通过官方 `ChatClient.AsIChatClient()` 读取普通或流式响应。MEAI 处理消息、文本、增量和用量映射。

SDK 默认生成 `max_completion_tokens`。DeepSeek、Qwen 和要求 `max_tokens` 的 Azure 部署通过 SDK 的 `Patch` 只写入 `max_tokens`。纯文本省略 `response_format`，让不支持结构化输出的端点可以接受降级后的文本请求。具名 Schema 通过原生选项传入，保留可选字段。采样值转成 `float` 会丢失精度时，使用 `Patch` 保留原值。[Azure 升级复验项](azure-configuration.md)

[ChatCompletionsProviderBase](../src/MS.Microservice.AI.Core/ChatCompletionsProviderBase.cs) 持有并发名额，管理超时、响应释放和追踪。[OpenAIChatTransport](../src/Shared/OpenAIChat/OpenAIChatTransport.cs) 将 SDK 请求送到原有命名 HTTP 客户端。每次调用独立持有请求号和完成依据，底层连接池由宿主管理。SDK 的自动重试和网络计时器已关闭，内置处理器不自动跟随重定向。Agent 传入零次重试时，格式降级和再次调用仍须由内核逐次批准。

[OpenAIChatStream](../src/Shared/OpenAIChat/OpenAIChatStream.cs) 在 SDK 解析前按行检查预算，识别仅有 `[DONE]` 的流和无空行的末帧。它一次只转交一条 `data:`，不会收集整段答案。MEAI 可能把结束原因重复带到尾部用量帧，Provider 会继续检查后续错误，最后只交付一次完成和用量。冲突的结束原因或累计 Token 数会使调用失败。

## 如何验证 Chat 协议

[协议矩阵](microsoft-extensions-ai-migration.md#protocol)按操作约束请求与结果。普通请求中省略 `stream` 与显式 `false` 等价。输出上限必须由目标模型支持的一个字段传达。结构化请求逐项验证 Schema 和 `strict`，不能依赖序列化字段的排列顺序。

消费流时按顺序读取文本，继续枚举到结束以接收尾部用量和错误。一次请求只结算一次。只有结束原因的更新与只有用量的更新可以分开。Chat Completions 还允许仅由 `[DONE]` 确认完成。空流、心跳或部分文字后没有完成信号时必须失败。Azure Responses 另按自己的终止事件判断。

[协议测试](../test/Shared/ChatProtocolTests.cs)通过受控传输验证生产行为。[SDK 对照](../test/MS.Microservice.AI.OpenAI.Tests/SdkChatParityTests.cs)用相同响应字节核对原生和 MEAI 接口可见的信息。后者记录特定版本的差异，升级时如果差异消失，应检查能否移除对应扩展。

## 收到 HTTP 200 后，生成仍可能失败

Chat Completions 的兼容端点可能在确认请求后立即发送响应头。若模型随后断开，服务只能在响应正文里说明原因。例如，流式接口可以先交付文字，再发送带 `error` 的数据帧。普通 JSON 也可能把错误放在 `choices[0].error`，与部分文本一起返回。[兼容端点的错误格式](https://openrouter.ai/docs/api_reference/errors-and-debugging#mid-stream-errors)

旧版只从普通响应的第一个 `choice` 取文本，从流式事件取 `delta.content` 和结束原因。事件里的错误对象被跳过，任何非空的结束原因都可以通过流结束检查。下面是一段简化的输入，调用方只应保留第一段文字。

| 到达顺序 | SSE 的 `data` | 旧版 | 当前版本 |
| --- | --- | --- | --- |
| 1 | `{"choices":[{"delta":{"content":"订单"}}]}` | 交付「订单」 | 交付「订单」 |
| 2 | `{"error":{"code":502},"choices":[{"finish_reason":"error"}]}` | 暂存结束原因 | 抛出 `AIProviderException` |
| 3 | `[DONE]` | 交付 `IsFinal = true` | 枚举已经结束，调用方没有收到成功终块 |

共享传输层在 SDK 解析前用 `JsonDocument` 检查顶层及首个 choice 的 `error`、`finish_reason=error`、无效的 choice 和超出计费范围的 Token 数。这个检查会额外扫描受限正文或当前帧，不构造第二套消息或用量对象。省略结束原因时不把 SDK 的默认值当成 `stop`。拒答标记取自 SDK 原生响应或增量，和 `content_filter` 一样抛出 `AIContentSafetyException`，即使同一帧包含格式合法的工具提案也不交付。

[DeepSeek](https://api-docs.deepseek.com/zh-cn/api/create-chat-completion/) 还用 `finish_reason: "aborted"` 和 `"insufficient_system_resource"` 表示生成中断。OpenAI 2.15.0 解析这两种结束原因会抛出 `ArgumentOutOfRangeException`，丢失已收到 HTTP 200 的证据。[OpenAIChatTransport.Inspect](../src/Shared/OpenAIChat/OpenAIChatTransport.cs) 在映射前将明确的生成失败归为非瞬时的 `ProviderUnavailable`，保留状态、模型及请求号。升级 SDK 时复跑 [C07 和 S04](../test/MS.Microservice.AI.DeepSeek.Tests/DeepSeekChatProviderTests.cs)。只有移除检查后仍能识别中断、阻止同帧文本交付并保留已发送证据，才能删除这项扩展。

[Qwen](https://help.aliyun.com/zh/model-studio/qwen-api-via-openai-chat-completions) 保留兼容模式的路径前缀。其 `reasoning_content` 不拼入答案，`choices: []` 尾帧的总用量只计一次。聊天请求遇到[百炼内容审核错误](https://help.aliyun.com/zh/model-studio/error-code) `DataInspectionFailed` 或 `data_inspection_failed` 时，[AIProviderErrors](../src/MS.Microservice.AI.Core/AIProviderErrors.cs) 会返回内容安全异常。即使 `error` 只有错误码，也会保留它。请求格式名称或 Schema 类型写错时保留 `InvalidRequest`，以免出题模块或 Agent 误判为不支持格式。[Qwen 复验用例](../test/MS.Microservice.AI.Qwen.Tests/QwenChatProviderTests.cs)

Azure Responses 使用自己的事件模型。[协议验收](../../docs/validation/T-20261224-MEAI-SDK/summary.md)

## 响应读取的资源边界

[AIResponseReader](../src/MS.Microservice.AI.Core/AIResponseReader.cs) 在公共 Chat/Media 传输层读取正文。请求使用 `ResponseHeadersRead`，收到状态后分别应用成功正文或错误正文预算。先用 `HttpContent.LoadIntoBufferAsync` 限制读取量。对于已缓冲的内容，该方法会直接返回，因此再用只计数字节的输出流核对实际长度。`Content-Length` 不能证明正文长度。

成功的 SSE 响应按块读取。行读取器在追加每段字符前检查上限，遇到 CR 就交付当前行，下一次读取再跳过可能出现的 LF。`StreamReader` 负责解码和 BOM。支持 LF、CR、CRLF 和没有行尾符的最后一行。每条 `data:` 应包含一条完整的 JSON 消息或显式完成标记。

正文和行超限都在进入重试分类前翻译成不可重试的 `ResponseInvalid`，异常保留请求上下文但不携带响应正文。读取继续使用既有尝试或整个流的 linked token；响应与并发租约仍由原有作用域释放。配置和默认值见[响应读取预算](../README.md#响应读取预算)。

## 为什么教育图像不放在 AI.Core

场景分组、视觉计划、提示词元素和参考图连续性是具体业务规则。
把它们放进 Core，会让普通聊天调用也依赖教育场景，并使 Qwen 通用注册携带场景适配。
因此它们共同位于 [samples/AI](../../samples/AI/MS.Microservice.Samples.EducationalImages/README.md)；
共享 QuestionGeneration 仍留在模块内。

阅读顺序：Abstractions → 模型解析/路由 → AIProductionPipeline → AIHttpExecution → 具体 Provider。
测试对应这些边界。新增 Provider 时复用共同策略，保留能力和解析差异，避免复制整套失败处理。
