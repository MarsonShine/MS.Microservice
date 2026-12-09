# 源生成器验收

| 项目 | 结果 |
| --- | --- |
| 事件分派 | 独立 NuGet 包生成公开的处理接口。订单聚合和跨程序集投影都在编译时检查缺失的重载。详细验收见下文。 |
| 后台任务 | 三个任务从各自的载荷、名称和版本声明生成注册与提交方法，提交错配载荷会收到 `CS1503`。[包消费和 Lab 验收](../T-SG-JOBS/summary.md) |
| 审计 DTO | 两个 Lab 控制器共用 Mapperly 映射。UTC ticks 和明细 JSON 各有显式转换，遗漏目标成员报 `RMG012`。[API 与诊断](../T-SG-MAPPER/summary.md) |
| 枚举格式化 | 基准项目接入 NetEscapades.EnumGenerators。两种已定义的搜索变更值在生成方法和泛型 `Enum.GetName` 下均分配 0 B。索引端到端收益仍待测量。[实测对照](../T-SG-ENUM/summary.md) |
| Excel 列映射 | CSV 和 XLSX 使用原有类型缓存。预热后，每种格式首次处理另一 DTO 与再处理一行的中位数相差约 1.2 ms。[四列 DTO 与万行实测](../../../src/MS.Microservice.Excel/README.md#首次导入与重复导入) |
| 敏感 DTO | 保留按类型缓存的字段计划。手写与属性投影的已有热路径测量均为 480 B/次，.NET 11 上复核了 `Secret` getter 不被读取。[采用生成代码的条件](../../components/cache-sensitive-performance.md#是否生成-dto-投影) |
| 内置生成器 | 重试日志、通知收件箱 JSON、密码正则分别接入 .NET 生成器。数字日志 ID 维持 0，`EventId.Name` 现在包含方法名。[兼容性验证](../T-SG-BUILTIN/summary.md) |

## 事件族分派

在 .NET SDK 11.0.101 上运行 `dotnet build MS.Microservice.slnx --no-restore -c Release`，0 个警告、0 个错误。Lab 测试按 `FullyQualifiedName~EventSourcing` 筛选，39 项通过。测试覆盖订单状态演进、投影、重放，以及收到未声明事件时保留原版本和更新时间。

运行 `pwsh -File build/verify-event-dispatch.ps1`。独立的事件项目只从本地 NuGet 源安装新包，另一程序集实现处理接口。按顺序处理五种事件得到 `12345`。声明第六种事件后，事件项目仍然构建成功，消费项目的唯一错误为 `CS0535`，指出 `Projection` 缺少 `IEventHandler<int>.Apply(int, Sixth)`。

## 集成后的验证

使用 SDK 11.0.101、.NET 11.0.1，从仓库根目录执行 `dotnet restore MS.Microservice.slnx --configfile nuget.config` 和 `dotnet build MS.Microservice.slnx -c Release --no-restore -m:4`。整解构建为 0 个警告、0 个错误。

使用 `dotnet test -c Release --no-build` 执行下列项目，合计 238 项通过，0 项跳过。Windows 默认临时目录在本机拒绝测试子进程写入；Lab、Notifications、Tasks 和 Search 复跑时将子进程的 `TEMP` 和 `TMP` 指向仓库下的 `artifacts/sg-test-temp`。

| 测试项目 | 范围 | 通过数 |
| --- | --- | ---: |
| Lab | EventSourcing、CsvTaskApi、TaskSearchToolsApi、TaskSearchCatalogApi、AuditToolsApi、SensitiveDataToolsApi | 46 |
| Core | Resilience、SensitiveDataTests | 79 |
| Notifications | LocalNotificationInboxTests | 27 |
| Tasks | MS.Microservice.Tasks.Tests | 31 |
| Search | MS.Microservice.Search.Tests | 10 |
| Architecture | MS.Microservice.Architecture.Tests | 45 |

从 Release 输出分别执行 `dotnet pack --no-build --no-restore`，生成事件分派和后台任务两个 1.0.0 版本的本地包。文档通过 `python -m mkdocs build --strict` 和 `python build/docs_site/check_site.py artifacts/docs-site`，422 篇文档进入索引，425 个 HTML 文件通过检查。
