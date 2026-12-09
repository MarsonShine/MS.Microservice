# 源生成器验收

## 事件族分派

在 .NET SDK 11.0.101 上运行 `dotnet build MS.Microservice.slnx --no-restore -c Release`，0 个警告、0 个错误。Lab 测试按 `FullyQualifiedName~EventSourcing` 筛选，39 项通过。测试覆盖订单状态演进、投影、重放，以及收到未声明事件时保留原版本和更新时间。

运行 `pwsh -File build/verify-event-dispatch.ps1`。独立的事件项目只从本地 NuGet 源安装新包，另一程序集实现处理接口。按顺序处理五种事件得到 `12345`。声明第六种事件后，事件项目仍然构建成功，消费项目的唯一错误为 `CS0535`，指出 `Projection` 缺少 `IEventHandler<int>.Apply(int, Sixth)`。
