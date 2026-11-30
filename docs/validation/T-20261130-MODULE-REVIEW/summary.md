# 公共模块正确性修复验收

2026-11-30，Windows，.NET SDK 11.0.100，起始提交 `8db6445`。表中的数字是完整模块 Release 测试结果，包含原有用例和此次新增的回归用例。

| 模块和本地提交 | 修复前可观察到的行为 | 修复后的验证 | 技术说明 |
| --- | --- | --- | --- |
| Excel · `dad66bd`、`08ec4a3` | 两个相邻长编号导出后相同，高精度金额被舍入。XLS 模板还会多出空尾行 | 168 通过，19 项可选性能基准跳过。检查单元格类型、读回值、页脚和总行数 | [数值写入](../../../src/MS.Microservice.Excel/docs/numeric-round-trip.md) · [插行区间](../../../src/MS.Microservice.Excel/docs/workbook-performance.md#先确定需要下移的原有行) |
| Audio · `beca359` | 同目录合并第二次运行时，192,046 字节的成品被截断到 46 字节 | 121 通过。重复生成的文件逐字节相同，后段解码失败时保留旧成品 | [文件发布时序](../../../src/MS.Microservice.Audio/docs/combine-publication.md) |
| Core · `354ec78` | 显式偏移被改写、处理中退订中断投递、成功返回的空结果绕过重试条件 | 1137 通过。验证 UTC 时刻、订阅快照、空结果和异常传播 | [代码对照](../../../src/MS.Microservice.Core/docs/time-events-and-null-results.md) · [模块验收](../T-20261130-CORE/summary.md) |
| Search · `2a5f22b` | 批次后一项的文本规范化失败，前一项仍可随下次发布出现 | 10 通过。检查失败批次全部不可见，之前成功缓冲的文档仍可发布 | [批次时序](../../../src/MS.Microservice.Search/docs/search-design.md#整批规范化与首次写入) · [模块验收](../T-20261130-SEARCH/summary.md) |
| Swagger · `31d19cf` | 应用挂在 `/tenant` 时 UI 返回 200，浏览器加载 JSON 返回 404 | 16 通过。按脚本给出的地址请求 JSON，覆盖根路径和子路径 | [浏览器路径解析](../../../src/MS.Microservice.Swagger/docs/performance-review.md#浏览器如何在子路径下找到文档) |
| Http.Resilience · `2ce13dd` | 首次 503 或传输异常可触发 `MOVE` 重发，503 也可触发 `LOCK` 重发 | 16 通过。验证四种已知安全方法、写方法和宿主自定义故障谓词 | [重试谓词](../../../src/MS.Microservice.Http.Resilience/README.md#哪些请求会再发一次) |
| HealthChecks.Redis · `7b54af3` | 首次同步解析连接耗时六秒时，五秒期限的就绪请求仍可能返回健康 | 12 通过。验证独立等待期限、并发共享、作用域释放和后续恢复 | [首次连接的时限](../../../src/MS.Microservice.HealthChecks.Redis/README.md#首次连接也计入五秒期限) · [模块验收](../T-20261130-REDIS/summary.md) |

在仓库根目录可用 `dotnet test test/MS.Microservice.Excel.Tests --no-restore -c Release` 重跑 Excel 模块。将项目名替换为对应模块即可运行其余六组。HTTP 与 Redis 使用可控依赖，Search 使用本地索引目录，Audio 使用本地音频文件。

## 公开 API

将 `8db6445` 与 `7b54af3` 的七个模块分别打成 `net11.0` 包，以同名旧包作为 `PackageValidationBaselinePath`。启用 `EnablePackageValidation` 和参数名检查 `ApiCompatEnableRuleCannotChangeParameterName`，允许兼容的新增成员。14 次打包成功，7 个新包均通过 SDK 的包验证。此检查覆盖公共签名，运行时语义由上表的模块测试验证。

仓库的历史 API 脚本另以 `883b907` 为基线。执行时本机缺少该提交锁定的 SDK `10.0.401`，脚本在旧包打包阶段退出，本次未取得对该历史版本的结果。

## 合并后的解决方案

| 执行方式 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: |
| `dotnet test MS.Microservice.slnx -c Release --no-restore -m:3`，编译并行测试 | 3786 | 2 | 158 |
| 单独复测 Documents.Rendering 的输出复制与超时清理两个方法，包含三个数据实例 | 3 | 0 | 0 |
| `dotnet test MS.Microservice.slnx -c Release --no-build -m:1`，同一批产物串行运行 49 个测试项目 | **3788** | **0** | **158** |

首次失败的用例分别是 `Render_CallerCopyFailureOrCancellationKeepsOwnershipAndMayLeavePartialBytes(cancel: false)` 和 `Render_TimeoutAndCleanupPermissionFailurePreserveBothCausesAndRetainedDirectory`，都使用真实 Edge 渲染进程。两次执行之间没有更改产品代码或测试。最后一次运行中 Documents.Rendering 为 99 通过、6 跳过，单独复测与串行复测均未再次出现这两个失败。首次失败的具体原因尚未确定。
