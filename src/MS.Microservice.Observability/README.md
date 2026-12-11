# 可观测性组件

AddMsOpenTelemetry(configuration) 注册 HTTP/runtime 观测，并采集应用 ActivitySource、
MS.Microservice.Messaging、Wolverine、MS.Microservice.AI 和 Npgsql。使用 Npgsql 的宿主会采集 PostgreSQL 命令 span。指标管线订阅 MS.Microservice.Caching 的聚合指标。默认不启用任何导出器。
宿主通过 OpenTelemetry:ConsoleExporterEnabled 或 OtlpExporterEnabled 显式开启；
OTLP 地址和凭据使用标准 OTEL_EXPORTER_OTLP_* 环境变量注入。

## 重复注册与追踪源的寿命

### 为什么只解析一个服务，遥测数据却可能发两次？

假设配置里已启用 OTLP，宿主入口和某个组件的初始化代码各注册了一次遥测。两处拿到的是同一份服务集合，合起来相当于这样写：

```csharp
services.AddMsOpenTelemetry(configuration);
services.AddMsOpenTelemetry(configuration);
```

先看平常说的“最后一次注册生效”。.NET 默认 DI 把每次 `AddSingleton` 的注册描述追加到 `IServiceCollection`。例如，先给 `INotifier` 注册邮件通知器，再注册短信通知器，构造函数只请求一个 `INotifier` 时，容器会选最后注册的短信通知器。两条描述都还在：如果构造函数请求 `IEnumerable<INotifier>`，它会按注册顺序得到邮件和短信两个通知器。

回到上面的两次调用。旧版每调用一次，就给追踪管线追加一次 `AddOtlpExporter()`，也给指标管线追加一次。即使业务只取出一个 `TracerProvider`，它的管线里也已经装了两个导出器。一个 span 结束并刷新管线时，两个导出器各发送一份。回归测试实际统计了 HTTP 请求：同一个具名 span 收到两次，同一个具名指标也收到两次。[导出次数回归测试](../../test/MS.Microservice.Observability.Tests/TelemetryResourceConfigurationTests.cs)

### 空的 Registration 怎么阻止第二次配置？

适配器给自己的注册取了一个私有类型名：

```csharp
private sealed class Registration;
```

它可以写成 `private sealed class Registration { }`。这里需要记住的信息只有一位：**这份服务集合里有没有一条类型为 `Registration` 的描述？** 查询和写入标记分别位于 `AddMsOpenTelemetry` 的开头和末尾：

```csharp
// Validate(resourceOptions) 之后
if (services.Any(descriptor => descriptor.ServiceType == typeof(Registration)))
{
    return services;
}

// 在这里配置追踪、指标和导出器，并注册 PlatformMetrics、PlatformTracing。
services.AddSingleton(new Registration());
```

第一次调用查不到标记，于是配置管线，最后留下标记。第二次调用仍会校验参数，但查到标记就直接返回，执行不到追加导出器的代码。同样的测试现在各收到一次。标记对象不需要字段，也不需要业务代码去解析它；另一个宿主使用自己的服务集合时，可以照常完成首次注册。

因此本模块采用首次有效注册的资源身份、采集源和导出选项。宿主仍可通过 OpenTelemetry SDK 显式添加自己的处理器或导出器。[完整注册方法](OpenTelemetryExtensions.cs)

### 追踪源由谁创建和释放？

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
