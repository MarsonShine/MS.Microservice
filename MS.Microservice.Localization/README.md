# MS.Microservice.Localization

在非 Web 宿主中引用 `MS.Microservice.Localization`，调用 `services.AddPlatformResources()` 后注入 `IStringLocalizer<T>`。将资源标记类型 `T` 与 `T.resx`、`T.zh-CN.resx` 放在相同命名空间对应的目录中。

Web 宿主引用 `MS.Microservice.Localization.AspNetCore`，使用以下默认配置即可支持英文和简体中文。

```csharp
using MS.Microservice.Localization.AspNetCore;

builder.Services.AddPlatformLocalization();
var app = builder.Build();
app.UsePlatformLocalization();
```

在异常处理中间件前调用 `UsePlatformLocalization()`。请求头 `Accept-Language: zh-CN` 选择简体中文，缺少请求头或无法匹配时回退到 `en-US`。使用 `LocalizedErrorResults.ToProblem` 时，4xx 原始标题及明细必须可公开，资源缺失时会直接使用这些内容。
