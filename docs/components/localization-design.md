# 本地化模块设计与实施路线

Reference 用 `Accept-Language` 选择错误提示的语言。切换语言只影响展示文字，HTTP 状态码、错误码和响应结构保持不变。

## 业务原因决定文案

[ProfileService](../../samples/Reference/MS.Microservice.Reference.Application/ProfileService.cs) 的两种冲突都返回 `409 / conflict`，客户端需要不同的处理提示。

| 业务原因（即资源键） | 中文标题 |
|---|---|
| `profile.already_exists` | 该登录身份已关联用户资料。 |
| `profile.version_conflict` | 用户资料已变更，请刷新后重试。 |

给共享 [Error](../../src/MS.Microservice.Core/Functional/Error.cs) 增加属性会改变 record 相等性和默认 JSON 输出。[ReferenceError](../../samples/Reference/MS.Microservice.Reference.Application/ReferenceError.cs) 单独携带原始错误、业务原因和可公开的格式参数。`CreateAsync` 和 `ChangeAsync` 直接返回 `Task<Either<ReferenceError, T>>`。旧调用方需重新编译，通过 `failure.Error` 读取原始错误。

[ProfileEndpoints](../../samples/Reference/MS.Microservice.Reference.Web/ProfileEndpoints.cs) 直接用业务原因查找 [ProfileResource](../../samples/Reference/MS.Microservice.Reference.Web/Localization/Profiles/ProfileResource.cs)。[LocalizedErrorResults](../../MS.Microservice.Localization/src/MS.Microservice.Localization.AspNetCore/LocalizedErrorResults.cs) 查找并格式化标题，再交给 [ApplicationErrorResults](../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/ApplicationErrorResults.cs) 处理状态码和公开明细。业务原因只在服务内传递。

## 模块边界

| 位置 | 职责 |
|---|---|
| `MS.Microservice.Localization` | 通过 `AddPlatformResources()` 注册 RESX 服务，校验默认语言和支持列表，提供通用错误资源。 |
| `MS.Microservice.Localization.AspNetCore` | 注册基础包，按请求选择界面语言，翻译公开错误和平台未知错误的标题。 |
| `Reference.Web` | 维护订单、资料和请求校验的资源。Domain 和 Application 无需引用本地化包。 |

## 宿主接入

[Reference](../../samples/Reference/MS.Microservice.Reference.Web/ReferenceHost.cs) 默认使用英语，[Lab](../../samples/Lab/MS.Microservice.Lab/Hosting/PlatformWebHost.cs) 默认使用简体中文。两者从 `appsettings.json` 的 `Localization` 节读取 `Enabled`、`DefaultCulture` 和 `SupportedCultures`。将 `Enabled` 设为 `false` 并重启后，平台跳过本地化注册和语言协商。即使宿主另行设置了界面语言，错误仍使用原始消息，固定提示读取中性资源，范围校验沿用 DataAnnotations 的结果。

```csharp
// AddServices
builder.Services.AddPlatformLocalization(builder.Configuration.GetSection("Localization"));
builder.Services.AddPlatformHttp(builder.Configuration);

// MapApplication
app.UsePlatformLocalization();
app.UsePlatformHttp();
```

两个宿主均支持 `en-US` 和 `zh-CN`，未匹配时各自使用默认语言。语言中间件先于异常处理运行，日期和数字沿用宿主格式。

- **4xx** 按当前语言、父级语言、默认资源的顺序查找。缺少业务原因或资源缺失时，沿用原有公开标题，保留 `details`。
- **5xx** 仅翻译平台生成的 `UnexpectedProblemDetails` 的 500 标题。宿主自定义的 5xx 保持原样，由宿主负责脱敏。未知错误和未处理异常都保留 `traceId`，隐藏内部消息及明细。资源缺失时使用固定英文安全标题。

Lab 保留 MVC 的错误结构。[LabResource](../../samples/Lab/MS.Microservice.Lab/Infrastructure/Http/LabResource.cs) 为统一错误标题、账号、订单和工具接口的固定提示选词。关闭协商时使用原文。业务层传入的动态明细不做文本匹配。

## 扩展校验规则

在规则产生处定义原因和参数。例如 [OrderLineSpec](../../samples/Reference/MS.Microservice.Reference.Domain/OrderLineSpec.cs) 定义 SKU 长度上限，Web 用 `order.sku_length` 模板中的 `{0}` 展示该值。新增规则时同步更新默认 RESX 和 `.zh-CN.resx`，避免从英文消息反推原因。

[分页范围校验](../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/minimal-api-validation.md) 直接使用 DataAnnotations 提供的字段名和上下限。幂等键校验按请求语言返回错误，成功响应仍按原请求回放。

语言选择、资料冲突、订单与参数校验三个阶段的验证结果见[验收记录](../validation/T-20261229-LOCALIZATION/summary.md)。
