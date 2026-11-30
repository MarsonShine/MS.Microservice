# Logging 模块的设计思路

日志是一项横切能力，不应让业务依赖 NLog 或 Serilog 的专用类型。
Core 提供请求上下文；AspNetCore 在请求进入和结束时维护它；
后端适配器把同一份上下文映射到日志系统。

## 上下文与生命周期

请求上下文用于串联 requestId、请求耗时等诊断数据，不等于经过身份验证的用户声明。
调用方传来的诊断头不能用于授权。上下文在请求结束时必须恢复或释放，避免并发请求互相污染。

中间件位于 HTTP 层，Worker 不应为了写日志引入 Web Host。
NLog/Serilog 配置由宿主决定，Core 不默认选择后端。
适配器负责字段映射和宿主接入，不负责业务事务。

## NLog 最低级别与目标路由

假设宿主使用默认的 `MinimumLevel = Information`，告警目标只接收 Error，普通目标保留 Info 及以上，另外希望丢弃框架类别的低级别日志。配置可以这样写。

```xml
<rules>
  <logger name="Framework.*" maxlevel="Info" final="true" />
  <logger name="*" levels="Error" writeTo="alerts" />
  <logger name="*" minlevel="Trace" writeTo="ordinary" />
</rules>
```

以前适配器遍历 XML 中的每条规则，把等级重新设为从 Info 到 Fatal。

```csharp
rule.SetLoggingLevels(nlogLevel, global::NLog.LogLevel.Fatal);
```

这会让 `alerts` 接收 Info，也会扩大第一条 `final` 规则，使 `Framework.*` 的 Error 提前结束路由。现在适配器只配置自己的规则。它匹配所有日志名称、没有目标，并设置 `Final = true`。最低级别为 Info 时，只有 Trace 和 Debug 会命中这条规则。其余事件交给 XML 的原始规则依次处理。

```csharp
MinimumLevelFilter.EnableLoggingForLevels(global::NLog.LogLevel.Trace,
    global::NLog.LogLevel.FromOrdinal(floor.Ordinal - 1));
configuration?.LoggingRules.Insert(0, MinimumLevelFilter);
```

| 事件 | 旧版的输出目标 | 当前的输出目标 |
| --- | --- | --- |
| App.Worker / Debug | 无 | 无 |
| App.Worker / Info | alerts、ordinary | ordinary |
| App.Worker / Error | alerts、ordinary | alerts、ordinary |
| Framework.Storage / Info | 无 | 无 |
| Framework.Storage / Error | 无 | alerts、ordinary |

过滤作用于 NLog 默认的 `LogManager.LogFactory`，通过 `ILogger` 记录和直接使用该工厂的原生日志都经过同一套规则。宿主可以用 XML 的 `globalThreshold` 进一步收紧。重复调用注册方法会复用前置规则，NLog 激活重新加载的配置后也会将它放到新规则列表的首位。进程内共用这个工厂的宿主也共用这项设置。

`LogLevel.None` 屏蔽全部六个事件等级。`MinimumLevel = null` 让已有配置决定等级。缺少文件且启用内置控制台配置时，未指定最低级别采用 Info，显式设置为 Debug 可输出 Debug。[适配器实现](../src/MS.Microservice.Logging.NLog/NLogConfigurationFactory.cs) · [配置与实测](../../docs/validation/T-B4-LOGGING/summary.md)

## 日志与可观测性组件的分工

Logging 关注日志字段、输出与后端；根 src 下的 Observability 负责 Trace/Metrics 采集与导出。
两者可以组合，也可以按需使用。消息 Id 适合日志定位，不适合成为无限增长的指标标签。

默认诊断使用标识、类型、耗时和结果，不依靠消息正文、密码、密钥或提示词排错。
异常文本也可能包含上游响应，因此不能以“异常日志”作为绕过内容边界的理由。

阅读顺序：Core 上下文 → AspNetCore 中间件 → 选择的后端适配器 → 相应测试。
详细配置见[模块 README](../README.md)。

## 请求作用域为什么使用 Holder

`MsRequestLoggingMiddleware` 每次请求调用 `RequestLogScope.Push`，请求结束时释放作用域。只在当前执行流恢复 `AsyncLocal.Value`，不能使此前继承该值的子任务失效；子任务可能在请求结束后继续把旧的 RequestId 等字段写入日志。现在每次 Push 创建可清空的 Holder，释放时先清空当前 Holder，再恢复外层 Holder。详细的执行流示例、三种写法的区别和使用条件见[技术文章](async-local-holder-lifetime.md)。

当前实现让 Holder 自身承担释放职责，保持嵌套恢复和对子流的失效保证。Windows x64、.NET 11.0.0 的普通 Push/Dispose 从独立句柄版本的 136 B/次降到 104 B/次。详见[四个项目的代码与实测](request-logging-performance.md)。NLog XML 与 Serilog 配置的 Native AOT 发布兼容性仍需单独验证。
