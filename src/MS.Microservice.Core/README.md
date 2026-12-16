# Core 通用工具

提供文件存储、摘要与 ZIP、文本与 JSON、函数式结果、集合、规格及 HTTP 辅助。引用本项目会同时引用 Domain.Primitives；不需要具体业务模型、数据库或 Lab 宿主。

## Rx 扩展迁移

从拆包版本起，仅使用 Core 的应用可以直接升级，Core 的依赖闭包中已移除 `System.Reactive`。使用 `Trace`、两个 `Partition` 重载、`Safety`、`PairWithPrevious` 或 `MergeAll` 的项目，请同时升级 Core 并添加同版本的 `MS.Microservice.Core.Reactive`，然后重新编译。保留原来的 `using MS.Microservice.Core.Extension;` 和方法调用即可。

这些扩展的声明类型已移入 [Core.Reactive 程序集](../MS.Microservice.Core.Reactive/IObservableExtensions.cs)。直接调用旧 Core 扩展的预编译库也需要重新构建并随应用部署。GitHub Packages 为这次拆包配置的版本是 `0.2.0`。

## 异步取消

`EitherExtensions.TryAsync`、`ExceptionalExtensions.TryAsync` 和 `ResultExtensions.TryAsync` 向调用方传播 `OperationCanceledException`。普通执行错误仍进入原失败分支。需要将取消转为业务错误的调用方应在自己的业务边界处理。同步 `Try` 的行为保持不变。

## 迁移旧进程内事件总线

Core 的 `IEvent`、`IEventBus`、`IEventHandler<TEvent>` 和 `EventBusManager` 会产生弃用警告。现有调用仍可运行。只用事件标记的代码可直接实现其父接口 `MS.Microservice.Core.Messaging.IIntegrationEvent`。需要进程内投递时，宿主应引用独立包 `MS.Microservice.EventBus`，按以下差异迁移。[注册到退订的完整示例](../MS.Microservice.EventBus/samples/basic-usage.md)

| 原调用的假设 | 迁移后如何保持业务语义 |
| --- | --- |
| 构造 `EventBusManager` 并传入已有处理器实例 | 在 DI 中调用 `AddInMemoryEventBus()`，按具体类型注册处理器，解析新包的 `IEventBus` 后调用 `Subscribe<TEvent,THandler>()`。一次匹配的发布共用一个作用域，实例是否复用取决于注册的生命周期。 |
| 同一实例可重复注册，一次 `UnSubscribe` 只移除首个匹配项 | 新包的 `Unsubscribe<TEvent,THandler>()` 按处理器类型退订。同一事件短名下重复注册同一处理器类型会抛出异常。原先承担不同职责的实例需要显式区分。 |
| `PublishAsync<TEvent>` 按泛型参数选择订阅 | 新包按对象的实际 CLR 类型投递，即使调用方持有基类变量。同短名的不同事件可分别投递，按名查询返回首次绑定的类型。异步调用继续用 `await PublishAsync(message)`，同步 `Publish` 会阻塞调用线程。 |
| 实现 `IEvent` 即可发布 | 消息派生自 `MS.Microservice.EventBus.Events.IntegrationEvent`，处理器实现新包的 `IIntegrationEventHandler<TEvent>.Handle`。已有其他基类的模型可映射成独立的事件对象。 |

若同时导入两个总线命名空间，遇到同名接口时可用限定名或别名。发布方应先确认消费者使用的包源能够还原替代包，再安排迁移窗口。[发布与本地消费](../../docs/components/consumption.md)

## 通用能力

| 能力 | 主要入口 | 实现与边界 |
| --- | --- | --- |
| 本地文件生命周期 | `IFileStorage`、`LocalFileStorage`、`StoredFileKey` | [存储设计](docs/local-file-storage-design.md) |
| 文件摘要与重复候选 | `FileHashHelper` | [摘要设计](docs/file-hashing-design.md) |
| ZIP 压缩与解压 | `ZipArchiveHelper` | [归档设计](docs/zip-archives-design.md) |
| 文本差异、编码、JSON | `TextDiff`、`TextEncodingConverter`、`JsonText` | [文本工具设计](docs/text-tools-design.md) |
| HTTP 调用与日志 | `LogHttpClient`、`LoggingHttpClientHandler` | [正文日志行为](Net/Http/body-logging.md) |
| 函数式结果与查询规格 | `Functional`、`Specification` | 公共类型注释；数据库执行由持久化组件提供 |
| 同键并发请求合并 | `Concurrent.SingleflightManager` | 兼容入口转发到 [Threading](../MS.Microservice.Threading/README.md#singleflight)，新接入可直接引用 Threading |
| 通用重试 | `RetryBuilder`、`RetryExecutor` | [次数、取消与兼容语义](Common/Advance/Resilience/README.md) |
| 业务缓存治理 | 独立的 [Caching](../../MS.Microservice.Caching/src/MS.Microservice.Caching/README.md) 组件 | Core 不再提供分布式缓存 JSON 扩展或缓存配置；弱引用工具在 `Memory` 中 |
| 敏感字段输出 | `SensitiveValues`、`SensitiveJson`、`LogSensitive` | [注册、扫描与执行链](docs/sensitive-data-design.md) |
| 审计操作上下文 | `AuditOperationContext`、`AuditOperationAttribute` | [EF 自动采集接入](../../MS.Microservice.Persistence/src/MS.Microservice.Persistence.EFCore/README.md#automatic-business-auditing)；Core 仅定义操作身份，不访问数据库 |

[时间偏移、事件订阅和空结果重试](docs/time-events-and-null-results.md)对照三个兼容入口的代码和输入输出，说明日期如何往返、发布如何读取订阅快照，以及哪种空结果会再次执行。

## 敏感字段

在 DTO 属性上声明 `[Sensitive(SensitiveKind.Phone)]`、`Email` 或 `Secret`，再接入需要保护的输出入口。手机号／邮箱输出掩码，Secret 从受保护输出中排除；业务实体或缓存对象中的原值保持不变。

```csharp
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MS.Microservice.Core.Security.SensitiveData;

var dto = new ProfileView { Phone = "13800138000", Email = "alice@example.com", InternalNote = "仅供演示" };
var protectedFields = SensitiveValues.Project(dto); // 日志／导出的扁平字段
logger.LogSensitive(LogLevel.Information, "profile.changed", dto);
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
jsonOptions.UseSensitiveValues();
var json = JsonSerializer.Serialize(dto, jsonOptions);

public sealed class ProfileView
{
    [Sensitive(SensitiveKind.Phone)] public string? Phone { get; set; }
    [Sensitive(SensitiveKind.Email)] public string? Email { get; set; }
    [Sensitive(SensitiveKind.Secret)] public string? InternalNote { get; set; }
}
```

| 使用场景 | 接入及结果 |
| --- | --- |
| 标量处理 | `SensitiveValues.Protect("13800138000", SensitiveKind.Phone)` 返回 `138****8000`；Email 示例返回 `a***@example.com` |
| JSON／HTTP 响应 | 对相应 JsonSerializerOptions 调用 `UseSensitiveValues()`；上例输出 Phone／Email 掩码，没有 InternalNote，反序列化仍接收原值 |
| 结构化日志 | `LogSensitive` 在提交 ILogger 前创建受保护状态，任意后端接收相同安全字段；关闭日志级别时不读取 DTO |
| Excel／CSV 等导出 | 将 `Project` 返回的扁平字段传给导出器，而不是直接传原 DTO；Secret 列不存在，源对象保持不变 |
| EF 自动审计 | 在已选入 `AuditChanges` 的实体属性上声明分类；Phone／Email 保存掩码，Secret 只记变更事实，见 [接入说明](../../MS.Microservice.Persistence/src/MS.Microservice.Persistence.EFCore/README.md#automatic-business-auditing) |

ASP.NET Core MVC 响应在注册控制器时接入：

```csharp
using MS.Microservice.Core.Security.SensitiveData;

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.UseSensitiveValues();
    });
```

接入后可直接 `return Ok(dto)`，响应按 DTO 属性上的标记处理。查看、修改与受保护导出可按 [Lab 示例](../../samples/Lab/MS.Microservice.Lab/README.md#敏感字段示例) 体验。

使用时需注意：

- `[Sensitive]` 只声明分类，各输出路径需分别接入。普通字符串日志、其他 JSON 配置和直接导出原 DTO 都不会自动保护；实体映射为 DTO 时，标记不会自动传递，DTO 也须声明。
- Phone／Email 必须用于 `string` 属性。Phone 识别 8–15 位数字，可带前导 `+`；Email 识别普通本地部分与 ASCII 域名。未识别格式完整遮盖，`null` 和空字符串保持原样。
- `Project` 只保留扁平标量字段，嵌套对象被省略；JSON 保护只影响写出，反序列化仍接收原值。需要完整值访问时，由宿主提供独立授权的 DTO／入口。
- JSON 和对象投影适配尚不支持 Native AOT／裁剪；直接调用标量 `Protect` 无此限制。

各入口的注册位置、标记扫描时机、值处理流程及 Lab 代码入口见 [敏感字段的注册、扫描与执行链](docs/sensitive-data-design.md)。


## 文件存储

```csharp
using MS.Microservice.Core.IO;

IFileStorage storage = new LocalFileStorage(storageDirectory);
var key = StoredFileKey.Create(".png");
await storage.WriteNewAsync(key, input, cancellationToken);
var metadata = await storage.GetMetadataAsync(key, cancellationToken);

await using (var saved = await storage.OpenReadAsync(key, cancellationToken))
    await saved.CopyToAsync(output, cancellationToken);

await storage.DeleteAsync(key, cancellationToken);
```

只需保存并获得新 key 时，可用 `new LocalFileStorage(storageDirectory).SaveAsync(input, ".png", cancellationToken)`。

| 参数／结果 | 规则 |
| --- | --- |
| `storageDirectory` | 可信、稳定、由宿主管理的目录；按需创建 |
| 扩展名 | 点加 1–9 个 ASCII 字母或数字；输出转为小写 |
| `key` | `StoredFileKey.Create` 生成的规范 key；不能传路径或大小写别名 |
| 输入流 | 从当前位置读取，不复位、不关闭 |
| 下载流 | 调用者释放；缺失抛出 `FileNotFoundException` |
| 元数据／删除 | 缺失元数据返回 `null`；删除缺失文件成功 |

写入不覆盖已有 key，失败不会发布部分文件。清理再次失败可能留下暂存文件，并以 `AggregateException` 保留原错误。取消不撤销已完成的发布或删除。本组件不校验上传类型／大小，也不负责用户权限、文件记录或过期清理；key 本身不是授权证明。

## 文件摘要与重复候选

```csharp
var sha256 = await FileHashHelper.ComputeSha256Async(filePath, cancellationToken);
var groups = await FileHashHelper.FindDuplicatesAsync(filePaths, cancellationToken);
```

摘要是 64 个大写十六进制字符。流重载读取当前位置至末尾并保持流打开。`filePaths` 是明确提供的稳定文件路径；结果按长度和 SHA-256 分组，不遍历目录、不自动删除，也不进行额外逐字节比较。检测到文件变化会失败，但这些检查不提供文件系统快照。

## ZIP

```csharp
await using (var destination = new FileStream("export.zip", FileMode.CreateNew, FileAccess.Write))
    await ZipArchiveHelper.CreateZipAsync("data", destination,
        cancellationToken: cancellationToken);

await using var archive = File.OpenRead("export.zip");
await ZipArchiveHelper.ExtractZipAsync(archive, "extracted",
    new ZipExtractionOptions { MaxEntries = 10_000 }, cancellationToken);
```

| 参数 | 默认／要求 |
| --- | --- |
| 压缩源目录 | 保留内部目录和空目录；输出必须在源目录外，不跟随链接 |
| 解压输入 | 可读、可定位；调用者释放 |
| 解压目标 | 必须不存在，父目录必须已存在；不覆盖 |
| `MaxEntries` | 10,000；允许零 |
| `MaxEntryBytes` | 512 MiB，按实际读取量检查 |
| `MaxTotalBytes` | 1 GiB，按实际读取量检查 |

路径、重复／冲突条目、链接和内容校验失败不会发布解压目录。调用者仍需限制归档文件大小并保持目录可信；CRC 不能证明来源真实性。压缩失败可能留下部分输出流，调用者应丢弃。只恢复内容和目录，不恢复权限、时间戳或链接。

## 文本与 JSON

```csharp
using System.Text;
using MS.Microservice.Core.Text;
using MS.Microservice.Core.Serialization;

var changes = TextDiff.Compare(original, updated);
await TextEncodingConverter.ConvertAsync(input, output,
    new UTF8Encoding(true, true),
    new UnicodeEncoding(false, false, true), cancellationToken);
var prettyJson = JsonText.Format(json);
var compactJson = JsonText.Format(json, indented: false);
```

| 入口／参数 | 行为与限制 |
| --- | --- |
| `TextDiff.Compare` | 精确比较行，保留空白及换行符；替换表示为删除和新增 |
| `maximumComparisonWork` | 默认 4,000,000，必须为正；不是输入长度上限 |
| 两个 `Encoding` | 明确决定编码、BOM 及回退策略，不自动检测；严格编码会拒绝无效字符 |
| 编码转换流 | 从当前位置处理并保持打开；不得原地转换；失败可能有部分输出 |
| `JsonText.Format` | 一个完整 JSON 值；不使用业务序列化策略；非法 JSON 抛出 `JsonException` |

JSON 排版和文本差异保留输入与结果在内存中，宿主应限制输入大小。编码转换采用缓冲处理；源编码匹配的 preamble 会消费，目标 BOM 按目标编码和输出位置决定。规范化标题与字段脱敏分别使用已有 `Common.TextNormalizer`、`Security.SecretField`，这些工具不自动替换它们。

## HTTP 与加密

`LogHttpClient.GetAsync` 支持属性对象或字典查询参数，省略 null、保留空字符串、展开集合；POST 使用 UTF-8 JSON。取消、状态错误和 JSON 错误分别保留原异常类型。每次请求的头不改动共享默认头。

`MS.WebHttpClient` 中的 `HttpClient.GetAsync(api, body)` 扩展与 `LogHttpClient` 共用查询参数合并规则：保留已有 query 和 fragment，没有有效参数时保持 URL 不变。泛型与原始响应扩展都可追加 `CancellationToken`；旧重载继续使用 `CancellationToken.None`。原始响应由调用者释放，泛型扩展在读取完成或失败后释放响应。泛型扩展对非成功状态、非 `application/json`（包括缺少 Content-Type）及无效 JSON 返回 `default`，取消和其他读取错误仍传播；`LogHttpClient` 保留严格的状态与 JSON 异常行为。

`LoggingHttpClientHandler` 开启 Information 日志时默认读取完整 URI 和正文。只需要元数据日志时，显式配置：

```csharp
using MS.Microservice.Core.Net.Http;

services.Configure<LoggingHttpClientHandlerOptions>(o => o.EnableRedaction = true);
services.AddTransient<LoggingHttpClientHandler>();
services.AddHttpClient("remote-api").AddHttpMessageHandler<LoggingHttpClientHandler>();
```

该模式仍记录不含查询串的路径，路径也应避免放凭据。日志读取与缓冲行为见[实现说明](Net/Http/body-logging.md)。

| 加密入口 | 使用限制 |
| --- | --- |
| [AES-256-GCM](Security/Cryptology/authenticated-encryption.md) | 调用者提供 32 字节密钥；旧 AES-ECB／3DES 已停用 |
| [RSA](Security/Cryptology/rsa-oaep.md) | 新密文使用 OAEP-SHA256 和版本前缀；保留无前缀旧密文读取 |
| `HmacSha256` | 显式提供密钥；普通 SHA-256 摘要不替代消息认证 |

依赖与复制方式见[组件消费](../../docs/components/consumption.md)，JSON 对象序列化配置见[配置说明](Serialization/json-configuration-reuse.md)。

## 源码与性能

从四个链表节点、三个差异行、一次 HTTP 请求等具体输入对照代码，见 [Core 性能源码导读](docs/performance-review.md)。各入口的 Release 耗时、托管分配和复测方法见[性能验收](../../docs/validation/CORE-PERFORMANCE/summary.md)。
