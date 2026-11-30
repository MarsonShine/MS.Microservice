# Redis 首次连接超时回归验收

2026-11-30，基线 `8db6445`，Windows、.NET SDK 11.0.100。范围覆盖 `MS.Microservice.HealthChecks.Redis` 的注册、就绪检查、单元测试和 README。

## 复现

按模块公开入口调用 `HealthCheckService.CheckHealthAsync()`，让 DI 的同步工厂等待手动信号，并把测试注册期限设为 250 ms。修复前，等待同一依赖的三个请求在三秒内仍无法全部返回，聚焦测试以 `TimeoutException` 失败。此前另用 README 示例的单例注册模拟六秒首次连接，五秒期限已过，健康服务却于 6040 ms 返回 `Healthy`。两次均使用进程内模拟连接。

## 验证结果

```powershell
dotnet restore test/MS.Microservice.HealthChecks.Redis.Tests --configfile nuget.config
dotnet test test/MS.Microservice.HealthChecks.Redis.Tests -c Release --no-restore
```

两个项目还原成功。完整模块测试通过 12 项，失败 0，跳过 0。

| 场景 | 通过条件 |
| --- | --- |
| 同步单例工厂及 scoped 工厂尚未返回 | 三个请求均在手动释放工厂前报告 `Unhealthy`，工厂仅进入一次，尚未发送 PING；释放后恢复 `Healthy` |
| 已发送 PING，请求方取消 | 请求按令牌取消。受控的 PING 完成前专用作用域保持有效，完成后作用域释放 |
| 单例工厂第一次抛出含敏感文本的异常 | 第一次报告固定失败描述并隐藏异常；第二次重新解析成功，工厂共调用两次 |
| 既有注册与 PING 行为 | 默认名称、五秒期限、就绪标签、显式启用、缺少连接、PING 成功／失败和取消用例均通过 |

受控测试验证健康检查服务收到的报告和资源释放顺序。未连接真实 Redis，TLS、认证和故障切换仍取决于接入宿主。同步工厂和在途 PING 自身的截止时间由 Redis 客户端配置。[关键代码及六秒示例](../../../src/MS.Microservice.HealthChecks.Redis/README.md#首次连接也计入五秒期限)
