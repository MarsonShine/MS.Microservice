# Observability 注册与导出验收

2026-12-01，基线 `f5619da`，Windows、.NET SDK 11.0.100。范围是 `AddMsOpenTelemetry` 的服务集合注册、应用追踪源的所有权及模块测试。

## 旧实现负对照

对同一 `IServiceCollection` 重复注册，使用真实的 `ActivityListener` 检查应用专用的源名称。服务尚未解析就已有源，构建两个根容器得到同一个 `PlatformTracing`；宿主预注册自己的实例时也会创建额外的源。三个生命周期用例在旧实现均失败。

启用 OTLP 后，测试为一个带唯一名称的 span 和一个计数器分别执行 `ForceFlush`。使用实际 SDK 的 HTTP/protobuf 导出器，传输末端用进程内 `HttpMessageHandler` 统计带有对应名称的请求，避免依赖网络与外部 Collector。

| 同一服务集合调用两次注册 | 带测试 span 的 HTTP 请求 | 带测试指标的 HTTP 请求 |
| --- | ---: | ---: |
| 旧实现 | 2 | 2 |
| 修复后 | 1 | 1 |

## Release 验收

```powershell
dotnet restore test/MS.Microservice.Observability.Tests --configfile nuget.config
dotnet test test/MS.Microservice.Observability.Tests -c Release --no-restore
```

完整模块测试 15 项通过，失败 0，跳过 0。回归覆盖注册后尚未解析服务、同容器多次解析、两个容器分别释放、外部实例保留、首次配置生效，以及追踪和指标的实际导出次数。两个根容器分别解析和释放时，对应名称的活动源数依次为 2、1、0。

测试未连接生产 Collector，亦未测量真实网络延迟或生产存储费用。[关键代码前后对照](../../../src/MS.Microservice.Observability/README.md#重复注册与追踪源的寿命)
