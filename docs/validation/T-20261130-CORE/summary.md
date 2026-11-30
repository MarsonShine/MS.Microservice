# Core 时间、订阅和重试验收

基线为 `8db6445bdb6f3a0f4d51dde8d4fada150a5f7dec`。运行环境为 Windows、.NET SDK 11.0.100、Release，日期为 2026-11-30。[模块说明与配图](../../../src/MS.Microservice.Core/docs/time-events-and-null-results.md)

| 契约 | 回归输入及观测结果 |
| --- | --- |
| 时间偏移和精度 | 显式 UTC 和 `-05:00` 读入后偏移正确。写回东八区后再次解析，时刻相等。`.1234567` 保留七位。历史裸时间沿用 `+08:00`，最大 UTC 时刻可往返，字符串转换器写 ISO 并保留显式偏移。 |
| 订阅快照 | 暂停第一次发布，在等待期间退订、重新订阅，首次调用序列为 A、B、B，下一次为 B、A；先前取到的订阅快照仍为 A、B、B。 |
| 空结果重试 | 同一策略先收到 `null` 再收到 `"ready"`，返回 `"ready"`。操作抛出时传播原异常，谓词调用次数保持不变。同一字符串策略遇到不兼容的 `int?` 空结果直接返回。 |

```powershell
dotnet test test/MS.Microservice.Core.Tests/MS.Microservice.Core.Tests.csproj -c Release
```

结果为 1137 个测试通过，0 个失败，0 个跳过。最初回归发现 UTC 极大值在东八区本地解析时越界，修复后上述完整套件通过。时间验证直接断言 UTC 时刻、输出文本及输入偏移。没有切换机器时区。

模块文档的 8 个相对链接及图像目标均存在；已渲染本地 Markdown 预览，核对订阅快照图两条分支的标注、箭头和成员顺序。
