# 时间偏移、事件订阅和空结果重试

## 同一个时刻怎样穿过 JSON

传入 `"2024-01-02T03:04:05.1234567Z"`，北京时间是当天的 11:04:05.1234567。旧转换器取解析结果的 `.DateTime`，留下 03:04:05 的表盘读数，再给它加上 `+08:00`。这样读到的时刻提前了八小时。写出时使用 `LocalDateTime`，同一数据又会随宿主时区改变。

```diff
- new DateTimeOffset(DateTimeOffset.Parse(text).DateTime, TimeSpan.FromHours(8))
+ wallTime.Kind == DateTimeKind.Unspecified
+     ? new DateTimeOffset(wallTime, LegacyOffset)
+     : DateTimeOffset.Parse(text, culture)
```

解析用 `AdjustToUniversal` 区分是否提供时区。裸时间的 `Kind` 是 `Unspecified`，沿用历史的东八区约定。带 `Z` 或数值偏移的字符串交给 `DateTimeOffset.Parse`，其偏移和时刻都会保留。历史格式及 ISO 输入优先按不变文化识别，其余历史输入沿用当前文化解析。[两个转换器](../Serialization/Converters/DateTimeOffsetConverter.cs)

| 入口 | 输入 | 结果 |
| --- | --- | --- |
| `DateTimeOffsetConverter.Read` | `2024-01-02 03:04:05` | `2024-01-02T03:04:05+08:00` |
| `DateTimeOffsetConverter.Write` | `2024-01-02T03:04:05-05:00` | `2024-01-02 16:04:05` |
| `DateTimeOffsetConverter.Write` | `2024-01-02T03:04:05.1234567Z` | `2024-01-02 11:04:05.1234567` |
| `StringDateTimeOffsetConverter.Write` | `2024-01-02 03:04:05` | `2024-01-02T03:04:05+08:00` |
| `StringDateTimeOffsetConverter.Write` | `2024-01-02T03:04:05-05:00` | `2024-01-02T03:04:05-05:00` |

日期属性按东八区写出，整秒仍使用 `yyyy-MM-dd HH:mm:ss`。小数秒最多保留七位，精度为 100 纳秒。只有 UTC 公元 9999 年最后八小时无法换算成可表示的东八区日期，此时写出带 `+00:00` 的 ISO 时间。字符串属性读取时原样返回，写入空字符串时仍输出默认 `DateTimeOffset` 的 ISO 表示。转换器须由调用者注册或标注在属性上。[往返示例与极值测试](../../../test/MS.Microservice.Core.Tests/Serialization/SerializationConverterTests.cs)

## 一次发布看见哪些订阅

以下记录解释 Core 兼容入口的并发语义。新接入的进程内订阅请参阅[独立 EventBus 的投递语义](../../MS.Microservice.EventBus/README.md#投递语义)。迁移时尤其要核对重复订阅和事件类型的选择。[迁移对照](../README.md#迁移旧进程内事件总线)

旧 `EventBusManager` 把可变的 `List<object>` 放进 `ConcurrentDictionary`。发布在 `await handler.Handle(evt)` 处暂停时，另一个调用可以修改正在枚举的列表。恢复发布后，枚举器会抛出集合已修改异常。原来的 `AsReadOnly()` 也会随底层列表一起变化。

```diff
- _eventHandlers[eventType].Add(handler);
+ _eventHandlers[eventType] = handlers.Add(handler);
```

这里的 `handlers` 是 `ImmutableList<object>`。订阅和退订在同一把锁内替换当前列表。发布拿到一份列表引用后就释放锁，再按注册顺序逐个等待处理器。图中 A 和 B 代表两个处理器实例，B 被注册了两次。[订阅表与发布循环](../EventBus/EventBusManager.cs)

![发布开始后修改订阅，原发布仍按 A、B、B 执行，下一次看到 B、A。](assets/core-subscription-snapshot.svg)

同一个实例重复订阅会被调用多次，一次退订移除首个匹配项。调用方之前拿到的 `GetEventHandlers<TEvent>()` 结果保留原成员和顺序。某个处理器抛出异常时，该次发布继续向调用方传播异常，后续处理器不会执行。本节适用于 `MS.Microservice.Core.EventBus.EventBusManager`。[暂停发布期间退订再订阅的测试](../../../test/MS.Microservice.Core.Tests/EventBus/EventBusManagerTests.cs)

## 用成功返回的 null 决定是否再试

```csharp
var policy = RetryBuilder.Create().WithFixedCount(1)
    .OnResult<string?>(value => value is null)
    .Build();
string? value = await policy.ExecuteAsync(ReadStatusAsync);
```

原来的 `result is TResult typedResult` 能匹配 `"ready"`，遇到 `null` 总是返回 `false`。现在结果条件先检查 `exception`，再检查实际值。值为空时，使用操作声明的返回类型 `T` 与策略输入类型 `TResult` 判断能否把这个空值交给谓词。[结果条件](../Common/Advance/Resilience/RetryCondition/ResultConditionRetryCondition.cs)

```diff
- if (result is TResult typedResult) return _condition(typedResult);
- return false;
+ // 常规值仍使用类型匹配。成功返回 null 时补上这条路径。
+ return result is null && default(TResult) is null
+     && typeof(TResult).IsAssignableFrom(typeof(T))
+     && _condition(default!);
```

| 第一次操作 | 谓词收到的值 | 执行结果 |
| --- | --- | --- |
| `Task<string?>` 成功返回 `null`，第二次返回 `"ready"` | 依次为 `null`、`"ready"` | 两次调用，返回 `"ready"` |
| `Task<string?>` 抛出异常 | 谓词不会执行 | 首次即传播原异常 |
| `Task<int?>` 成功返回 `null` | `int?` 与该字符串策略类型不兼容 | 首次返回 `null` |

.NET 在运行时把 `string` 与 `string?` 视为同一类型，所以处理可能返回空引用的操作时，谓词本身也应能处理空值。重试次数、耗尽后的异常及取消优先级沿用执行器原有约定。[执行器行为](../Common/Advance/Resilience/README.md) · [从公开入口运行的测试](../../../test/MS.Microservice.Core.Tests/Common/Advance/Resilience/RetryExecutionContractTests.cs)
