# 缓存回源名额释放验收

基线 `ae2b308`，Windows，.NET SDK 11.0.100，Release。目标是一次缓存指标监听器异常结束后，同一治理实例仍能从数据源加载其他键。[机制与前后对照](../../../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/design.md#监听器抛错时谁归还回源名额)

| 验收 | 结果 |
| --- | --- |
| 只增加回归测试，执行原实现 | 1 失败。监听器已释放，读取下一个冷键仍抛 `CacheLoadLimitException`。 |
| 修复后执行相同回归 | 1 通过。首个调用传播同一监听器异常，工厂调用数和耗时测量数均为 0。随后无关键 B、原键 A 的两次回源均成功。 |
| 完整 Caching 解决方案 | Caching 9 通过；Caching.Redis 16 通过、1 跳过。总计 25 通过、0 失败、1 跳过。 |

```powershell
dotnet test MS.Microservice.Caching/test/MS.Microservice.Caching.Tests/MS.Microservice.Caching.Tests.csproj -c Release --filter FullyQualifiedName~FailingLoadCounterListenerDoesNotConsumeFutureSourceCapacity
dotnet test MS.Microservice.Caching/MS.Microservice.Caching.slnx -c Release
```

回归使用真实 HybridCache 和 MeterListener，将 MaximumConcurrentLoads 设为 1。Redis 实库用例因未设置 `MS_CACHE_REDIS_TEST_CONNECTION` 而跳过，本次未验证真实 Redis。注册、共享内存后端及治理层均已运行相应测试。

另用仓库外程序在两个独立服务容器间运行共享内存后端检查。原生 `string` 和 `byte[]` 的 `null` 在 L2 命中时分别变为空字符串和空数组；`byte[]` 的 L1 再读也变为空数组。普通 DTO 和可空整数对照仍为 `null`。显式为这两种类型注册 `AddGovernedJson`，新写入的 `null` 可往返。跨实例的编码迁移约束见[缓存协议说明](../../../MS.Microservice.Caching/src/MS.Microservice.Caching/docs/design.md#共享缓存对空字符串和空字节数组的解释)。
