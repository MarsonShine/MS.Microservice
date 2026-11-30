# NLog 目标路由与最低级别验收

2026-11-30，基线 `481ce26`，Windows、.NET SDK 11.0.100、NLog 6.1.3。验证范围为 NLog 配置适配器、包内 XML 示例及整个 Logging 解决方案。

## 旧实现复现

通过 `Host.CreateApplicationBuilder().ConfigureMsNLog(...)` 加载临时 XML，使用 `ILogger` 向 Error 告警目标和普通目标写日志。配置最前面有一条只丢弃 `Framework.*` 低级别事件的 `final` 规则，全局最低级别沿用默认 Information。

```powershell
dotnet test MS.Microservice.Logging/test/MS.Microservice.Logging.NLog.Tests -c Release --no-restore --filter FullyQualifiedName~MinimumLevelPreservesXmlTargetLevelsAndFinalRules
```

负对照失败 1 项。告警目标预期收到 `["app error", "framework error"]`，实际收到 `["app info", "app error"]`。前者的多余 Info 和后者的缺失 Error 来自同一处规则等级改写。

## Release 验收

```powershell
dotnet restore MS.Microservice.Logging/MS.Microservice.Logging.slnx --configfile nuget.config
dotnet test MS.Microservice.Logging/MS.Microservice.Logging.slnx -c Release --no-restore
```

| 测试程序集 | 通过 |
| --- | ---: |
| Logging.Core.Tests | 15 |
| Logging.AspNetCore.Tests | 18 |
| Logging.NLog.Tests | 8 |
| Logging.Serilog.Tests | 5 |

共 46 项通过，失败 0，跳过 0。NLog 回归使用真实的 MemoryTarget 收集事件，覆盖重复注册、原生 Debug 的全局过滤、两个目标的精确投递、拒绝级别 None、Debug 回退和未指定级别的 Info 回退。将 XML 告警规则从 Error 改为 Warn，调用 NLog 的 `Reload()` 并激活后，告警目标仅收到 `app warning`。包内示例也已验证 Microsoft 类别的 Info 被过滤，Warning 启用。

配置切换采用 NLog 公开的重新加载入口，未依赖文件系统监视器的回调时间。生产网络目标和 Native AOT 未验证。[关键代码和路由对照](../../../MS.Microservice.Logging/docs/design.md#nlog-最低级别与目标路由)
