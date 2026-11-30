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

假设有两个日志目标：`ordinary` 保存日常运行记录，`alerts` 只接收 Error。订单任务写一条“处理完成”（Info），应该只在 `ordinary` 里看见；存储组件写一条“保存失败”（Error），值班人员既应该收到告警，也应该能从日常日志中查到这次失败。

应用启动时设置了 `MinimumLevel = Information`。这里的 `Information` 就是 NLog 配置里的 `Info`。Trace 和 Debug 先被过滤，剩下的日志再从上到下匹配 XML。所以下面即使写了 `minlevel="Trace"`，普通目标也收不到前面已经滤掉的 Debug。

```xml
<rules>
  <logger name="Framework.*" maxlevel="Info" final="true" />
  <logger name="*" levels="Error" writeTo="alerts" />
  <logger name="*" minlevel="Trace" writeTo="ordinary" />
</rules>
```

**跟着两条日志走一遍。**

- `App.Worker` 写 Info。它达到了宿主下限。第一条规则只管 `Framework.*`，第二条只收 Error，因此只有第三条命中，写入 `ordinary`。
- `Framework.Storage` 写 Error。类别符合第一条规则，但 Error 高于它的上限 Info，所以这条规则的 `final` 不生效。第二条把日志写入 `alerts`，第三条又把它写入 `ordinary`。如果同一个组件写的是 Info，第一条就会命中：它没有 `writeTo`，又设置了 `final="true"`，因此这条日志到此结束，两个目标都收不到。

### 以前为什么会漏掉错误告警

旧适配器加载完 XML 后，对**每一条**规则执行了同一行代码：

```csharp
rule.SetLoggingLevels(nlogLevel, global::NLog.LogLevel.Fatal);
```

宿主下限是 Info 时，这行代码把每条规则的匹配范围都改成了 **Info 到 Fatal**。于是第二条原本只收 Error 的规则开始接收订单任务的 Info；第一条原本只拦低级别框架日志的规则也开始拦 Error，`Framework.Storage` 的“保存失败”甚至到不了告警目标。

现在适配器把宿主下限放在 XML 规则前面，保留每条 XML 规则自己的等级。下面两行配置的是适配器自己的过滤规则。宿主选 Info 时，下限的前一级是 Debug，所以这条规则只拦 Trace 和 Debug。

```csharp
MinimumLevelFilter.EnableLoggingForLevels(global::NLog.LogLevel.Trace,
    global::NLog.LogLevel.FromOrdinal(_minimumLevel.Ordinal - 1));
configuration?.LoggingRules.Insert(0, MinimumLevelFilter);
```

### 配置下限时的几个边界

- `MinimumLevel = None` 关闭从 Trace 到 Fatal 的全部六个等级。显式设为 `null` 时，已有 NLog 配置决定哪些等级可以输出。
- 配置文件缺失且启用内置控制台配置时，`null` 使用 Info。若需要查看调试日志，显式设置 `MinimumLevel = Debug` 即可。
- 这些规则作用于默认的 `LogManager.LogFactory`。通过宿主的 `ILogger` 写入，或直接从这个工厂取得原生 Logger，都会经过它们。一个进程内共用该工厂的宿主也共用这份配置。

<details markdown="1">
<summary>如果应用会重新加载 nlog.config</summary>

重复注册不会叠加多条过滤规则。NLog 重新加载 XML 时会换一份规则列表，因此适配器也在默认日志工厂上保留宿主下限。若 XML 自己设置了更严格的 `globalThreshold`（例如 Warn），就按 Warn 过滤。

有一种情况需要留意：宿主要求 Info，新 XML 却显式将 `globalThreshold` 调低到 Debug。如果应用提前订阅了 NLog 的 `ConfigurationChanged`，并在该回调里直接用原生 Logger 写 Debug，这条日志有可能先于适配器重新安装过滤规则到达目标。需要在重载回调中写日志时，应让 XML 的全局下限与宿主一致或更严格。

</details>

[适配器实现](../src/MS.Microservice.Logging.NLog/NLogConfigurationFactory.cs) · [实际投递结果与配置重载测试](../../docs/validation/T-B4-LOGGING/summary.md)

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
