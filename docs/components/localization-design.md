# 本地化模块设计与实施路线

Reference 用 `Accept-Language` 选择错误提示的语言。切换语言只影响展示文字，HTTP 状态码、错误码和响应结构保持不变。

## 业务原因决定文案

[ProfileService](../../samples/Reference/MS.Microservice.Reference.Application/ProfileService.cs) 的两种冲突都返回 `409 / conflict`，客户端需要不同的处理提示。

| 业务原因 | ProfileResource 资源键 | 中文标题 |
|---|---|---|
| `profile.already_exists` | `AlreadyExists` | 该登录身份已关联用户资料。 |
| `profile.version_conflict` | `VersionConflict` | 用户资料已变更，请刷新后重试。 |

给共享 [Error](../../src/MS.Microservice.Core/Functional/Error.cs) 增加属性会改变 record 相等性和默认 JSON 输出。[ReferenceError](../../samples/Reference/MS.Microservice.Reference.Application/ReferenceError.cs) 单独携带原始错误、业务原因和可公开的格式参数。Web 调用 `CreateWithReasonAsync` 或 `ChangeWithReasonAsync`，原方法仍返回原有的 `Either<Error, T>`。

[ProfileEndpoints](../../samples/Reference/MS.Microservice.Reference.Web/ProfileEndpoints.cs) 通过 [ProfileResource](../../samples/Reference/MS.Microservice.Reference.Web/Localization/Profiles/ProfileResource.cs) 将原因映射到资源键。[LocalizedErrorResults](../../MS.Microservice.Localization/src/MS.Microservice.Localization.AspNetCore/LocalizedErrorResults.cs) 查找并格式化标题，再交给 [ApplicationErrorResults](../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/ApplicationErrorResults.cs) 处理状态码和公开明细。业务原因只在服务内传递。

## 模块边界

| 位置 | 职责 |
|---|---|
| `MS.Microservice.Localization` | 通过 `AddPlatformResources()` 注册 RESX 服务，校验默认语言和支持列表，提供通用错误资源。 |
| `MS.Microservice.Localization.AspNetCore` | 注册基础包，按请求选择界面语言，处理错误标题和 5xx 回退。 |
| `Reference.Web` | 维护订单、资料和请求校验的资源。Domain 和 Application 无需引用本地化包。 |

## 宿主接入

[Reference](../../samples/Reference/MS.Microservice.Reference.Web/ReferenceHost.cs) 默认使用英语，[Lab](../../samples/Lab/MS.Microservice.Lab/Hosting/PlatformWebHost.cs) 默认使用简体中文。两者从 `appsettings.json` 的 `Localization` 节读取 `Enabled`、`DefaultCulture` 和 `SupportedCultures`。将 `Enabled` 设为 `false` 并重启即可停止请求语言协商和通用 5xx 标题替换，RESX 仍可直接使用。

```csharp
// AddServices
builder.Services.AddPlatformLocalization(builder.Configuration.GetSection("Localization"));
builder.Services.AddPlatformHttp(builder.Configuration);

// MapApplication
app.UsePlatformLocalization();
app.UsePlatformHttp();
```

两个宿主均支持 `en-US` 和 `zh-CN`，未匹配时各自使用默认语言。语言中间件先于异常处理运行，日期和数字沿用宿主格式。

- **4xx** 按当前语言、父级语言、默认资源的顺序查找。业务原因未映射或资源缺失时，沿用原有公开标题，保留 `details`。
- **5xx** 在写出 ProblemDetails 前统一设置通用标题。未知错误和未处理异常都保留 `traceId`，隐藏内部消息及明细。资源缺失时使用固定英文安全标题。

Lab 保留 MVC 的错误结构。[LabResource](../../samples/Lab/MS.Microservice.Lab/Infrastructure/Http/LabResource.cs) 为统一错误标题、账号、订单和工具接口的固定提示选词。关闭协商时使用原文。业务层传入的动态明细不做文本匹配。

## 扩展校验规则

在规则产生处定义原因和参数。例如 [OrderLineSpec](../../samples/Reference/MS.Microservice.Reference.Domain/OrderLineSpec.cs) 定义 SKU 长度上限，Web 用 `SkuLength` 模板中的 `{0}` 展示该值。新增规则时同步更新键映射、默认 RESX 和 `.zh-CN.resx`，避免从英文消息反推原因。

[分页范围校验](../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/minimal-api-validation.md) 直接使用 DataAnnotations 提供的字段名和上下限。幂等键校验按请求语言返回错误，成功响应仍按原请求回放。

语言选择、资料冲突、订单与参数校验三个阶段的验证结果见[验收记录](../validation/T-20261229-LOCALIZATION/summary.md)。
