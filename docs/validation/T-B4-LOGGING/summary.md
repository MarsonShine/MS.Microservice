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

## 配置生效时的观察器

后续任务 `T-B4-LOGGING-RELOAD`，基线 `14a6aad`。在注册适配器前先订阅默认 `LogFactory.ConfigurationChanged`，让观察器在新配置刚生效时记录 Debug、Info 和 Error。宿主下限为 Info，普通 XML 没有设置 `globalThreshold`。旧实现依赖这个事件把规则补入新配置。聚焦测试预期内存目标收到 `["runtime:info", "runtime:error"]`，实收三条，多出了 `runtime:debug`。

```powershell
dotnet test MS.Microservice.Logging/test/MS.Microservice.Logging.NLog.Tests -c Release --no-restore --filter FullyQualifiedName~XmlReloadFiltersDuringActivation
dotnet test MS.Microservice.Logging/MS.Microservice.Logging.slnx -c Release --no-restore
```

修复后，XML 配置仍由 NLog 原生解析。宿主下限高于当前 `LogManager.GlobalThreshold` 时，适配器保存原值并提高工厂阈值。重载文件未重新降低该阈值时，即使新的目标规则已生效且适配器尚未收到事件，工厂也会先过滤 Debug。

| 激活时点 | XML 设置 | 观察器实际写入内存目标 |
| --- | --- | --- |
| 第一次 `Reload()` | 沿用工厂阈值 | `runtime:info`、`runtime:error` |
| 第二次 `Reload()` | 明确把原生阈值提高为 Warn | `runtime:error` |

`runtime` 来自程序对 NLog 变量的重写。两次重载均重新读取真实文件，并在解析相对 include 里的目标布局时保留该变量。第二版 XML 启用监视，NLog 返回的监视清单包含主 XML 和被包含的目标文件。测试还验证了清除宿主下限时恢复原生阈值，以及保留调用方后来提高的阈值。

完整 Release 验收通过 48 项，失败 0，跳过 0，其中 Core 15、AspNetCore 18、NLog 10、Serilog 5。此结果覆盖 NLog 默认工厂、普通 XML 重载及更严格的原生阈值。若新 XML 显式把 `globalThreshold` 降到宿主下限以下，NLog 会在读取 XML 时立即应用它；适配器在配置变更通知里重新收紧之前，更早的观察器仍可能看到这次放宽。测试按原生读取和激活顺序驱动连续重载，未测操作系统文件变更通知的延迟。
