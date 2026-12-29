# 本地化模块设计与实施路线

首版从 Reference 的用户资料冲突入手。业务层返回稳定的错误原因，Web 按请求语言生成 `ProblemDetails.title`。切换语言时，HTTP 状态码、错误码和响应结构保持不变。

## 用业务原因选择文案

[ProfileService](../../samples/Reference/MS.Microservice.Reference.Application/ProfileService.cs) 中有两种冲突，都返回 HTTP 409 和 `code = conflict`。如果只按 `code` 翻译，用户就不知道该换一个身份，还是刷新资料后重试。

| 业务原因 | ProfileResource 资源键 | 中文标题 |
|---|---|---|
| `profile.already_exists` | `AlreadyExists` | 该登录身份已关联用户资料。 |
| `profile.version_conflict` | `VersionConflict` | 用户资料已变更，请刷新后重试。 |

在 Application 中用 `ProfileErrors` 集中创建错误。拟为 [Error](../../src/MS.Microservice.Core/Functional/Error.cs) 增加可选的 `Reason` 属性，保留原构造函数和英文 `Message`。业务分支只需返回 `Left(ProfileErrors.VersionConflict())`。

在 [ProfileEndpoints.Respond](../../samples/Reference/MS.Microservice.Reference.Web/ProfileEndpoints.cs) 中按上表将 `Reason` 映射到资源键，用 `IStringLocalizer<ProfileResource>` 取标题，再调用 [ApplicationErrorResults.ToProblem](../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/ApplicationErrorResults.cs)。沿用现有状态码映射，`Reason` 仅供内部选词。不要反查英文原文或解析异常消息。

## 模块边界

| 位置 | 职责 |
|---|---|
| `MS.Microservice.Localization` | 注册 .NET 本地化服务，校验默认语言和支持列表，提供通用错误资源。 |
| `MS.Microservice.Localization.AspNetCore` | 配置请求语言中间件，提供 `LocalizedErrorResults`，统一处理标题回退和 500 响应。 |
| `Reference.Web` | 组合两个包，维护业务原因映射和各模块的 RESX 文件。Domain 和 Application 无需引用本地化包。 |

业务资源按功能放置。例如在 `Localization/Profiles/` 中并排存放标记类型 `ProfileResource.cs`、英文默认资源 `ProfileResource.resx` 和中文资源 `ProfileResource.zh-CN.resx`。

## 宿主接入与回退

在 [ReferenceHost](../../samples/Reference/MS.Microservice.Reference.Web/ReferenceHost.cs) 的两个入口分别接入以下拟议 API。

```csharp
// AddServices
builder.Services.AddPlatformLocalization(options =>
{
    options.DefaultCulture = "en-US";
    options.SupportedCultures = ["en-US", "zh-CN"];
});

// MapApplication
app.UsePlatformLocalization();
app.UsePlatformHttp();
```

首版只从 `Accept-Language` 选择支持的 UI 语言，未匹配时使用英文。将语言中间件放在异常处理之前，保持原有日期和数字格式设置。

- **4xx** 按当前语言、父级语言、默认资源的顺序查找。原因未映射或 `ResourceNotFound` 为真时，沿用原有可公开的标题。首版保留 `details` 原值。
- **5xx** 在 `ProblemDetails` 写出前统一使用通用错误资源，覆盖未知错误和 [ServiceHost](../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/ServiceHost.cs) 捕获的异常。资源缺失时使用固定英文安全标题，保留 `traceId`，不得返回异常消息或内部明细。

## 实施顺序与验收

1. **打通语言选择。** 创建两个包，用中英文并发请求验证语言隔离，覆盖缺少请求头、不支持的语言和资源缺失。
2. **接入两种资料冲突。** 先检查新增 `Reason` 对 record 相等性、序列化和已有调用方的影响。若破坏既有契约，将原因保留在 Reference 专用错误类型中。验证两种冲突各自返回正确标题，均保留 `409 / conflict`，并验证两条 500 路径都不泄露内部信息。
3. **推广到订单和参数校验。** 在校验产生处保留规则标识和参数，由 Web 格式化文案。用仓库外的示例应用引用本地 NuGet 包，确认发布后仍能加载中文附属程序集。
