# 缓存治理的职责与取舍

使用与监测接入见 [README](../README.md)。本文解释治理层的责任、旧实现替换和数据流。

## 依赖与读取流程

HybridCache 提供本地／共享读取、序列化和同实例并发加载合并。IGovernedCache 是应用侧的策略入口，GovernedCache 默认实现只约束键、策略、源加载预算和聚合监测，不再维护第二套缓存字典或逐键锁。

~~~mermaid
---
config:
  flowchart: { rankSpacing: 28, nodeSpacing: 28, padding: 10 }
---
flowchart TD
    accTitle: 缓存读取与回源预算
    entry["GetOrCreateAsync<br/>校验键、工厂和取消状态"]
    lookup{"HybridCache<br/>本地或共享缓存命中？"}
    direct["直接调用业务加载器"]
    hit(["返回缓存值"])
    load["合并同实例同键的回源<br/>领取回源名额"]
    factory["记录 cache.source.loads<br/>执行业务加载器"]
    release["finally 归还名额<br/>记录 cache.source.duration"]
    fill(["HybridCache 回填缓存"])

    entry -->|关闭或绕过| direct
    entry -->|启用：记录 cache.requests| lookup
    lookup -->|命中| hit
    lookup -->|未命中| load
    load -->|取得名额| factory --> release
    release -->|加载成功| fill
    release -->|加载失败或取消| failure["异常返回调用方"]
    load -->|预算耗尽| reject["记录 cache.source.rejected<br/>抛出 CacheLoadLimitException"]
~~~

预算耗尽只记录 cache.source.rejected，工厂没有开始，不记录加载次数或时长。工厂异常交回 HybridCache 和调用方，不作为不存在结果保存。已开始的失败／取消仍记录加载次数和时长，因此本组指标不是成功率指标。

关闭或绕过时直接调用加载器，跳过缓存预算与缓存指标。删除仍可清除先前值；绕过 Set 不回填。加载器接收组合取消令牌并负责依赖生命周期，不应捕获可能随首个请求释放的 DbContext。

### 监听器抛错时，谁归还回源名额

每个正在回源的键占用一个 `SemaphoreSlim` 名额。`MeterListener` 在发出测量值的线程上同步运行。若监听 `cache.source.loads` 的回调抛错，`Loads.Add` 就会抛错，业务加载器尚未开始执行。

旧代码的保护范围从调用加载器才开始。并发上限为 1 时，只需一次监听器异常就能把可用名额从 1 永久减为 0，随后即使注销监听器，其他冷键也会因 `CacheLoadLimitException` 失败。现在从成功领取名额开始安排归还，并在计数通知成功后记录工厂开始时间。[名额申请与归还](../GovernedCache.cs)

```diff
- var started = Stopwatch.GetTimestamp();
- Loads.Add(1, regionTag);
- try { return await load.Factory(load.State, token); }
+ long? started = null;
+ try
+ {
+     Loads.Add(1, regionTag);
+     started = Stopwatch.GetTimestamp();
+     return await load.Factory(load.State, token);
+ }
  finally
  {
      owner._loadBudget.Release();
-     LoadDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, regionTag);
+     if (started is { } timestamp)
+     {
+         LoadDuration.Record(Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds, regionTag);
+     }
  }
```

上例将 `region` 的标签参数简写为 `regionTag`。表格按调用发生的顺序列出唯一名额的可用数量。

| 操作 | 旧代码 | 当前代码 |
| --- | --- | --- |
| 键 A 未命中并领取名额 | 0 | 0 |
| 加载计数监听器抛错，业务工厂未执行 | 0 | 1，释放名额，本次无工厂耗时 |
| 注销监听器后读取冷键 B | 0，回源被拒绝 | 工厂执行，结束后恢复为 1 |
| 重新读取 A | 0，回源被拒绝 | 工厂执行，A 得到新的缓存值 |

本次调用仍传播同步监听器抛出的异常。只有加载器已经开始执行才记录 `cache.source.duration`，包括工厂失败和取消，计时从通知成功后开始。名额先于耗时上报归还。[公开入口回归](../../../test/MS.Microservice.Caching.Tests/GovernedCacheTests.cs)

## 键与策略

键在创建时对类型名称、Scope 和资源标识的长度前缀编码计算 SHA-256，再加入应用与 region。长度前缀防止分隔符拼接碰撞；类型参与身份防止不同 DTO 误用同一键。数据格式版本由 region 表达。摘要隐藏键原文，但不是授权或存储加密。

策略构造时生成不可变 HybridCacheEntryOptions。同一身份应采用一致策略，绝对过期避免热项无限续期，本地 TTL 不超过共享 TTL。正常值与 null 共用固定 TTL，保留一次原生读取；按结果动态设置负缓存 TTL 需要额外状态或另一缓存路径，本版不引入。

传递值类型 state 与静态委托，避免每次命中新增捕获对象。摘要、类型元数据和策略在各自适当位置预建或复用；原生缓存本身的分配仍受 DTO 类型、序列化和监听器影响，不能只凭静态委托宣称整个路径零分配。

### 共享缓存对空字符串和空字节数组的解释

旧实现将业务值直接交给 HybridCache 11。其默认序列化器把 `null` 和空值都写为零字节，第二个实例无法还原缺失状态。对 `byte[]`，同实例再次读取也可能得到空数组。

现在 `SetAsync` 和回源工厂都先调用 `CachePayload<T>.Encode`，命中或完成回源后统一解码。旁路调用仍直接返回业务值。下表按默认序列化器显示值载荷的十六进制字节，不含 HybridCache 元数据。

| 业务值 | 原载荷 | 新载荷 | 新实例读回 |
| --- | --- | --- | --- |
| `(string?)null` 或 `(byte[]?)null` | 空 | `00` | `null` |
| 空串或空数组 | 空 | 空 | 空串或空数组 |
| 一个 NUL 字符或字节数组 `[0]` | `00` | `00 00` | 原始 NUL 或 `[0]` |
| `[0, 1]` | `00 01` | `00 00 01` | `[0, 1]` |
| `"A"` | `41` | `41` | `"A"` |

单个零是缺失标记。业务内容以零开头时，在前面多写一个零，读取时去掉它。其余非空内容可以直接交给后端，不必为普通文本或二进制正文复制一份。这个规则只应用于按 `string` 或 `byte[]` 创建的治理键，不改变宿主共享的序列化器注册。自定义序列化器接收的是标记或转义后的值，须能精确往返这些值。[编码与解码](../CachePayload.cs) · [统一读写入口](../GovernedCache.cs)

~~~diff
-_backend.SetAsync(key.Value, value, key.Policy.Options, ...)
+_backend.SetAsync(key.Value, CachePayload<T>.Encode(value), key.Policy.Options, ...)
~~~

这两类键直接使用 `应用名/v2/区域/摘要`。部署新版后首次读取从数据源加载；旧键按原 TTL 到期，没有双读、回填或双删。其他类型沿用原键。显式删除调用与写入使用同一个新版物理键。原始 HybridCache 客户端如需共享业务值，应通过治理接口访问这两类条目。[两个独立 L1 的回归测试](../../../test/MS.Microservice.Caching.Tests/SharedCacheTests.cs) · [Redis 实库测试](../../../test/MS.Microservice.Caching.Redis.Tests/RedisIntegrationTests.cs)

## 监测为什么改用 Meter

旧 Lab 实现把缓存值、键元数据、操作列表和缓冲日志作为一条独立链路：CacheManager 调用 ICacheStore／IKeyStore，CacheMetadata 保存创建／访问／更新时间与读写计数，OperationLogBuffer 缓冲事件并定期刷新。它主要使用内存存储，不是持久审计库，但会额外维护逐键状态、操作对象和计时器。

现在将缓存正确性与监测职责分开。值的有效期、读取与加载合并由 HybridCache 维护；Meter 只发布数值，由 dotnet-counters 或 OpenTelemetry 监听。Counter／Histogram 不持有完整键、用户 Scope 或逐次操作记录，收集器承担聚合、导出和历史保留。已有 Observability 接入订阅该 Meter，Caching 包不反向依赖导出器。

| 旧能力 | 新实现 | 取舍 |
| --- | --- | --- |
| 每键 Get／Set／Update 计数 | 区域级读取请求和源加载 Counter | 不等价；源加载不等于写入次数，也没有逐键统计 |
| 创建／最近访问／更新时间、值类型 | 无相应指标 | 不维护驻留元数据查询 API |
| 操作列表及成功／失败记录 | 原生缓存诊断、调用方错误处理 | 不提供历史回放或由这些 Counter 推导错误率 |
| 操作缓冲、定时刷新 | Meter → 外部收集器／导出器 | 不再运行缓存专用日志刷新计时器；导出器可有自己的周期任务 |
| 完整键定位 | 指标只使用固定 region | 控制序列基数和标识泄露；需要定位时由宿主设计受控日志 |

这次替换保留了聚合容量观察，主动放弃逐键监测模型。缓存容量、当前驻留数量、逐键操作审计与精确层级命中率没有被 Meter 自动补齐；后续若出现这些需求，应分别选择原生后端统计、受控诊断接口或独立审计方案，不把无界操作列表重新放入读取路径。

Meter 不自己保存历史累计值。未订阅时，后来启动的监听器不能回放过去操作；观察窗口、聚合和持久保存由监听器决定。Histogram 的时间单位为 ms，统计的是源工厂，不能把其 P95 当作缓存读取或 HTTP 请求 P95。

## 标签与性能

指标仅按固定 region 分类，不使用完整键、Scope、资源 ID 或用户输入作标签。区域数量仍由宿主管理。请求 Counter 位于启用读取路径；源计数和时长仅在真正执行工厂时记录。无监听器与有监听器都需要分别测量，导出器的聚合、序列化与网络 I/O 还应与治理层成本分开报告。

[性能记录](../../../../docs/components/cache-sensitive-performance.md)分别报告原生／治理读取、键构建和监听开销；没有把“预建键命中零分配”扩大为所有业务访问零分配。

## 事务、失效与故障

数据库提交与缓存失效没有共同事务。提交前删除可能让旧数据重新填充，因此业务提交后失效。若必须保证通知最终产生，可在同一业务事务写 Outbox，再异步处理失效；发送确认不代表所有实例已清理本地副本。

删除不能阻止已启动的旧加载回填，共享后端删除也不使其他实例 L1 立即失效。要求严格新鲜的数据绕过缓存；更严格的版本协议和全实例广播需要独立用例验证，竞争消费的业务队列不完成广播。

后端故障行为沿用 HybridCache，源预算限制同时回源数量，不是全局请求限流。宿主负责总缓存容量、后端连接、提交结果不确定时的处置、可靠失效、访问权限和保留期。
