# 后台任务强类型契约验收

2026-12-09 在 Windows 和 .NET 11 的 Release 配置下验证了生成器的包消费、载荷诊断与 Lab 现有任务。

| 检查 | 结果 |
| --- | --- |
| 独立包 | 分别对 `MS.Microservice.Tasks/build/MS.Microservice.Tasks.Generators` 与 `MS.Microservice.Tasks/src/MS.Microservice.Tasks` 执行 `dotnet pack -c Release -p:PackageVersion=1.0.0-jobs-local -o artifacts/jobs-feed`，两个包均成功生成。 |
| 模块边界 | `Get-SharedProjects` 仅枚举 Tasks、Coravel、Dashboard 和 EFCore 四个运行时组件。生成器包内含 `analyzers/dotnet/cs/MS.Microservice.Tasks.Generators.dll` 和 README。Release 的 `ComponentBoundaryTests` 通过 13 个。 |
| 包消费 | 新建 net11.0 控制台工程，只引用上述两个 NuGet 包。以 `[JobContract<Report>("report.export", 2)]` 声明契约，注册具体处理器，将 `new Report(41)` 提交到 `reports` 队列。断言注册成功，名称、版本、JSON、队列及最大执行次数均符合预期。 |
| 错误载荷 | 在同一个工程中将第三个参数换成 `OtherPayload`，Release 编译返回 CS1503，定位到调用方的参数 3，提示无法从 OtherPayload 转换为 Report。 |
| 名称与声明诊断 | 另从本地包编译位于 `@event.变更` 命名空间的契约。C# 关键字作为类型名时，强类型注册和创建仍然成功。任务名为 null、空串、含非法字符、长度 129，以及版本为 0 的五个声明各在特性处报告 `MSJOB002`。 |
| 实际调用方 | 下列 5 个 Lab 测试全部通过，覆盖 CSV 导入／导出、文档索引及搜索目录恢复。 |

```powershell
dotnet test test/MS.Microservice.Lab.Tests/MS.Microservice.Lab.Tests.csproj -c Release --filter "FullyQualifiedName~CsvTaskApiTests|FullyQualifiedName~TaskSearchToolsApiTests|FullyQualifiedName~TaskSearchCatalogApiTests"
```

[声明和接入示例](../../../MS.Microservice.Tasks/docs/job-contracts.md)
