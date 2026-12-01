# 可观测性组件

AddMsOpenTelemetry(configuration) 注册 HTTP/runtime 观测，并采集应用 ActivitySource、
MS.Microservice.Messaging、Wolverine、MS.Microservice.AI，并订阅 MS.Microservice.Caching 的聚合指标。默认不启用任何导出器。
宿主通过 OpenTelemetry:ConsoleExporterEnabled 或 OtlpExporterEnabled 显式开启；
OTLP 地址和凭据使用标准 OTEL_EXPORTER_OTLP_* 环境变量注入。

## 重复注册与追踪源的寿命

假设宿主入口和组件初始化都对同一个 `IServiceCollection` 调用了 `AddMsOpenTelemetry`。旧版的两次调用分别为追踪和指标追加 OTLP 导出器。业务只结束一个 span、提交一个计数，测试接收端却为每个信号收到了两次发送。现在第一次有效注册决定本模块的资源身份、采集源和导出选项。后续调用仍校验传入配置，然后复用已经注册的管线。宿主仍可通过 OpenTelemetry SDK 添加自己的处理器或导出器。

追踪源还有一层生命周期要处理。旧版先创建实例，再让依赖注入容器判断是否接纳注册。

```csharp
services.TryAddSingleton(new PlatformTracing(resourceOptions.ActivitySourceName));
```

`PlatformTracing` 的构造函数会立即创建 `ActivitySource`。即使宿主已注册自己的实例，这行代码也会创建一个多余的源。容器对传入的现成实例按外部所有处理，销毁容器时不会释放它。

现在传入创建实例的工厂。容器在首次解析 `PlatformTracing` 时才创建它，并在自己销毁时调用它的 `Dispose()`。

```csharp
services.TryAddSingleton(_ => new PlatformTracing(resourceOptions.ActivitySourceName));
```

| 同一服务集合、两个根容器 | 监听器能发现的应用追踪源数 |
| --- | ---: |
| 重复注册，尚未解析服务 | 0 |
| 两个容器分别首次解析 | 2 |
| 释放其中一个容器 | 1 |
| 释放第二个容器 | 0 |

宿主自行传入的 `PlatformTracing` 实例仍由宿主释放。`PlatformMetrics` 继续由容器按类型创建。[注册实现](OpenTelemetryExtensions.cs) · [导出次数和释放顺序验收](../../docs/validation/T-B5-OBSERVABILITY/summary.md)

缓存组件启用后发布 `cache.requests`、`cache.source.loads`、`cache.source.rejected` 和 `cache.source.duration`，按固定 region 分类。加载时长包含失败／取消的工厂，不是 HTTP 耗时；这些指标不提供逐键历史或精确层级命中率。接入示例及统计口径见 [Caching README](../../MS.Microservice.Caching/src/MS.Microservice.Caching/README.md#监测如何读取怎样解释)。

自研实现提供 messaging.operations、messaging.operation.duration 和 messaging.stored_messages。
结果标签区分 published、consumed、duplicate、busy、dead_letter、lease_lost 等；
stored_messages 按 provider/queue/state 标识未完成与死信记录，默认 30 秒采样。
指标不以 MessageId 为标签，避免无限增加时间序列。日志/Trace 可用 MessageId、CorrelationId 定位单条消息。
数据库中断时积压指标保留上次采样值，结合 readiness 和存储错误日志判断，不能将旧值视作实时状态。

Wolverine 使用原生恢复和执行指标。采集 Meter 使用 Wolverine*，ActivitySource 使用 Wolverine；
详见 [官方观测说明](https://wolverinefx.net/guide/logging)。
不能把 Handler 返回视作原生事务已经提交，自定义业务成功计数以数据库结果为准。

## 时长指标的标签分配

`PlatformMetrics` 为 outbox 发布和 inbox 处理记录时长时，会附带一个固定的 `outcome` 标签。原实现每次 `Histogram.Record` 都创建单元素 `KeyValuePair[]`，即使没有指标监听器也会分配。四种标签值由代码中的固定分支决定，因此现在每种值只创建一次标签数组，记录时复用；`failed` 可同时用于 outbox 和 inbox。指标名、计数器、时长值和标签内容不变，也没有增加反射或动态代码。

[微基准](../../benchmarks/MS.Microservice.Observability.Benchmarks/Program.cs)在 Windows x64、.NET 10.0.12、Release 下对同一 `PlatformMetrics` 实例执行五轮、每轮 200,000 次，取中位数。优化前源码是提交 `6dec9ab`。监听器场景只启用 `MeterListener` 并接收测量，不包含实际导出器的序列化或 I/O。

| 场景 | 修改前 | 修改后 | 分配修改前 | 分配修改后 |
| --- | ---: | ---: | ---: | ---: |
| 无监听器，inbox processed | 60.2 ns/次 | 50.0 ns/次 | 40 B/次 | 0 B/次 |
| 无监听器，outbox dead letter | 121.9 ns/次 | 72.9 ns/次 | 40 B/次 | 0 B/次 |
| 有监听器，inbox processed | 112.7 ns/次 | 69.4 ns/次 | 40 B/次 | 0 B/次 |
| 有监听器，outbox dead letter | 138.2 ns/次 | 107.0 ns/次 | 40 B/次 | 0 B/次 |

可运行 `dotnet run --project benchmarks/MS.Microservice.Observability.Benchmarks/MS.Microservice.Observability.Benchmarks.csproj -c Release` 复测。固定标签的数组只在类型初始化时分配；若未来标签改成按请求生成，应重新评估缓存键和基数，不应把动态值加到这些共享数组。
