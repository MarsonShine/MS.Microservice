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
请求与正文由每次尝试重建，不能重复发送已经使用过的 HttpRequestMessage。

流式 Chat 已经交付的文本不能收回，所以收到部分输出后不能自动重试整段响应。
它保留独立的流解析、整个流的截止时间和完成标记检查。媒体响应则有二进制、URL 等不同结构。

调用方取消不代表 Provider 不可用，必须先识别调用方取消，再判断超时重试。
成本报告失败也不应把成功响应改为失败；
[AIProductionPipeline](../src/MS.Microservice.AI.Core/AIProductionPipeline.cs)将观测失败与模型调用结果分开。
报告器是尽力而为的观测扩展，不是事务性计费账本。

## 如何验证 Chat 协议

[协议矩阵](microsoft-extensions-ai-migration.md#protocol)按操作约束请求与结果。普通请求中省略 `stream` 与显式 `false` 等价。输出上限必须由目标模型支持的一个字段传达。结构化请求逐项验证 Schema 和 `strict`，不能依赖序列化字段的排列顺序。

消费流时按顺序读取文本，继续枚举到结束以接收尾部用量和错误。一次请求只结算一次。只有结束原因的更新与只有用量的更新可以分开。Chat Completions 还允许仅由 `[DONE]` 确认完成。空流、心跳或部分文字后没有完成信号时必须失败。Azure Responses 另按自己的终止事件判断。

[协议测试](../test/MS.Microservice.AI.OpenAI.Tests/ChatProtocolTests.cs)通过受控传输验证生产行为。[SDK 对照](../test/MS.Microservice.AI.OpenAI.Tests/SdkChatParityTests.cs)用相同响应字节核对原生和 MEAI 接口可见的信息。后者记录特定版本的差异，升级时如果差异消失，应检查能否移除对应扩展。

## 收到 HTTP 200 后，生成仍可能失败

Chat Completions 的兼容端点可能在确认请求后立即发送响应头。若模型随后断开，服务只能在响应正文里说明原因。例如，流式接口可以先交付文字，再发送带 `error` 的数据帧。普通 JSON 也可能把错误放在 `choices[0].error`，与部分文本一起返回。[兼容端点的错误格式](https://openrouter.ai/docs/api_reference/errors-and-debugging#mid-stream-errors)

旧版只从普通响应的第一个 `choice` 取文本，从流式事件取 `delta.content` 和结束原因。事件里的错误对象被跳过，任何非空的结束原因都可以通过流结束检查。下面是一段简化的输入，调用方只应保留第一段文字。

| 到达顺序 | SSE 的 `data` | 旧版 | 当前版本 |
| --- | --- | --- | --- |
| 1 | `{"choices":[{"delta":{"content":"订单"}}]}` | 交付「订单」 | 交付「订单」 |
| 2 | `{"error":{"code":502},"choices":[{"finish_reason":"error"}]}` | 暂存结束原因 | 抛出 `AIProviderException` |
| 3 | `[DONE]` | 交付 `IsFinal = true` | 枚举已经结束，调用方没有收到成功终块 |

以前，普通请求直接使用 `envelope.Choices[0]`，流式请求还会在 `Choices.Count == 0` 时跳到下一帧。现在两个入口共用 `ReadChoice`，先检查生成结果，再读取文本或跳过纯用量帧。下面是判定失败的条件。

```csharp
if (envelope.Error.ValueKind == JsonValueKind.Object || choice?.Error.ValueKind == JsonValueKind.Object
    || choice?.FinishReason == "error")
{
    throw new AIProviderException($"AI provider '{Name}' reported a chat generation failure.",
        AIErrorCodes.ProviderUnavailable, provider: Name, model: model.Model, scenario: model.Scenario,
        requestId: request.RequestId, providerRequestId: providerRequestId, statusCode: (int)statusCode);
}
```

写入正文的生成失败映射为 `ProviderUnavailable`。异常保留实际 HTTP 状态、模型和请求标识，错误消息采用固定描述。解析器不会按供应商私有的正文错误码猜测是否适合重发，已收到的文本也不会通过重试重复交付。正常的 `stop`、`length`、纯用量帧和 `[DONE]` 继续按原协议处理。Azure Responses 有自己的事件模型和解析器。[共享解析实现](../src/MS.Microservice.AI.Core/OpenAICompatibleChatProviderBase.cs) · [验收记录](../../docs/validation/T-B3-AI/summary.md)

## 响应读取的资源边界

[AIResponseReader](../src/MS.Microservice.AI.Core/AIResponseReader.cs) 在公共 Chat/Media 传输层读取正文。请求使用 `ResponseHeadersRead`，收到状态后分别应用成功正文或错误正文预算，再交给原有解析器。正文仍使用 .NET `HttpContent.LoadIntoBufferAsync` 的有界缓冲和取消能力；由于它会跳过已缓冲内容的新限额，随后将已有缓冲写入只计数字节的 sink，核对实际长度而不再分配一份正文。`Content-Length` 不作为实际长度的证明。

成功 SSE 响应不整包缓冲。行读取器向 `StreamReader` 每次请求一个字符，在追加字符前检查上限；以延迟消费 LF 的状态保留 CRLF 语义，遇到 CR 即交付已完成的行，不等待下一次网络输入。`StreamReader` 继续负责解码和 BOM，行读取器只负责边界，现有单 `data:` 行解析协议不变。

正文和行超限都在进入重试分类前翻译成不可重试的 `ResponseInvalid`，异常保留请求上下文但不携带响应正文。读取继续使用既有尝试或整个流的 linked token；响应与并发租约仍由原有作用域释放。配置和默认值见[响应读取预算](../README.md#响应读取预算)。

## 为什么教育图像不放在 AI.Core

场景分组、视觉计划、提示词元素和参考图连续性是具体业务规则。
把它们放进 Core，会让普通聊天调用也依赖教育场景，并使 Qwen 通用注册携带场景适配。
因此它们共同位于 [samples/AI](../../samples/AI/MS.Microservice.Samples.EducationalImages/README.md)；
共享 QuestionGeneration 仍留在模块内。

阅读顺序：Abstractions → 模型解析/路由 → AIProductionPipeline → AIHttpExecution → 具体 Provider。
测试对应这些边界。新增 Provider 时复用共同策略，保留能力和解析差异，避免复制整套失败处理。
