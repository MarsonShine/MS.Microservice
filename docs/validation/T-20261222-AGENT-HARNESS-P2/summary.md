# P2 模型和工具边界验收

2026-12-22 在当前分支以 .NET 11 Release 验证。P1 的设计文档、只读实现和测试在本阶段开始时仍在工作区，与 P2 一起纳入版本控制。

[模型边界测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/ModelBoundaryTests.cs)使用仓库 OpenAI 提供商，替换最后一层 HTTP 传输。只剩一次请求额度时，无论格式不支持还是收到 503，传输层都只收到一次请求。另一次运行经历格式降级和临时错误，共一次决策、三次发送。缺失回执保留预留费用，收到用量后才结算。

结构非法、孤立代理项、伪造审批字段、重复字段、超出授权范围的资源和无法通过参数校验的请求均未触发查询。工具输出不合格或查询后撤权时，后续模型请求数均为零。首次测试编译报告 IDE0055，按项目排版后复测通过。

```powershell
dotnet build MS.Microservice.AI/MS.Microservice.AI.slnx --no-restore -c Release
dotnet test MS.Microservice.AI/MS.Microservice.AI.slnx --no-build -c Release
dotnet test test/MS.Microservice.Architecture.Tests/MS.Microservice.Architecture.Tests.csproj --no-restore -c Release
```

AI 解决方案构建 0 警告、0 错误，302 项测试通过，含 41 项 Agent Harness 测试。架构测试 46 项通过，两组均无失败或跳过。未访问付费模型。计量结论适用于受控传输，其他提供商及自定义 HTTP 处理器接入时需复查重试、重定向和费用上界。
