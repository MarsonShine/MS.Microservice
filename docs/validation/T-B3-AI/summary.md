# AI Chat Completions 生成失败验收

2026-11-30，基线 `a4f8c8a`，Windows，.NET SDK 11.0.100。检查范围为公共 Chat Completions 解析器以及通过该实现提供普通和流式响应的适配器。

## 旧版负对照

通过 OpenAI 适配器的公开调用入口注入可控 HTTP 响应，响应头为 200。普通 JSON 携带部分文本。SSE 先交付一个文本片段，随后发送错误帧和 `[DONE]`。两种发送方式都测试顶层 `error` 对象、首个 choice 的 `error` 对象、`finish_reason: "error"` 三种信号。

```powershell
dotnet test MS.Microservice.AI/test/MS.Microservice.AI.OpenAI.Tests -c Release --no-restore --filter FullyQualifiedName~GenerationFailureIn
```

六个用例全部失败，断言报告 `No exception was thrown`。普通响应正常返回，SSE 被当作完成返回给调用方。

## 修改后的 Release 验收

```powershell
dotnet restore MS.Microservice.AI/MS.Microservice.AI.slnx --configfile nuget.config
dotnet test MS.Microservice.AI/MS.Microservice.AI.slnx -c Release --no-restore
```

| 程序集 | 通过 |
| --- | ---: |
| Core | 109 |
| OpenAI | 38 |
| Azure | 57 |
| DeepSeek | 10 |
| Qwen | 13 |
| QuestionGeneration | 21 |

共 248 项通过，失败 0，跳过 0。六个错误用例均收到 `ProviderUnavailable`，保留实际 HTTP 200 和提供方请求标识，仅发送一次请求。流式用例只收到了错误帧前的文字。正常完成、`length`、显式 `error: null` 和尾部用量帧继续通过。

测试使用进程内模拟响应，未向供应商发送真实请求。支持范围是当前适配器读取的首个 choice，以及与它关联的顶层错误。Azure 的 Responses 协议使用独立解析器。[关键代码与事件顺序](../../../MS.Microservice.AI/docs/design.md)
