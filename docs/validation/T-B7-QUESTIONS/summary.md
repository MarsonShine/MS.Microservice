# 题目评审输入与准入条件验收

基线 `bfa72a5`，Windows，.NET SDK 11.0.100，Release。验证两个公开边界：一是 `AIChatQuestionModelClient` 实际交给 `IAIChatClient` 的用户 JSON，二是 `QuestionGenerationHarness.GenerateAsync` 返回的题目与停止原因。[具体题目、请求与判定代码](../../../MS.Microservice.AI/src/MS.Microservice.AI.QuestionGeneration/docs/ARCHITECTURE.md#短答题从请求到准入)

| 输入 | 基线 | 修复后 |
| --- | --- | --- |
| Review 和 Repair 处理“二加二等于几？”、答案“四” | 两条用户消息里的 candidate 均只含 blueprintId、questionType | 两个 candidate 均为 JSON 对象，与具体 ShortAnswerCandidate 的序列化结果逐字段等值 |
| 两项评分 95、90，Accept，另报一项不可修复的 Error 或 Critical | 题目被接受 | 两次逻辑调用后返回 ValidationFailed，不能通过 CommitAccepted 登记 |
| 相同评分，Accept，仅带 Warning | 接受无重复的候选 | 同样接受并允许登记 |
| 相同评分，Accept，但题干有可修复 Error | 原题直接被接受 | 一次定向修复后重新校验、独立复审，四次调用后返回修正版 |

```powershell
dotnet test MS.Microservice.AI/test/MS.Microservice.AI.QuestionGeneration.Tests/MS.Microservice.AI.QuestionGeneration.Tests.csproj -c Release --filter "FullyQualifiedName~ModelReceivesTheCompleteHostCandidate|FullyQualifiedName~ReviewerAccept"
dotnet test MS.Microservice.AI/MS.Microservice.AI.slnx -c Release
```

定向负对照为 5 失败、1 通过（仅 Warning 的兼容用例）；修复后 6 项全部通过。完整 AI Release 解决方案 254 通过，0 失败、0 跳过，包括 QuestionGeneration 27、Core 109、OpenAI 38、Azure 57、DeepSeek 10、Qwen 13。

题目采用宿主派生模型，聊天传输使用本地测试实现捕获请求和返回预设评审；这些结果验证数据和控制流，不代表对线上模型出题质量的测量。技术文档已按站点 Markdown 和 Mermaid 配置渲染，核对评审至去重的条件、修复回路和相对链接。
