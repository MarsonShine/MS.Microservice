# MS.Microservice.Localization

在非 Web 宿主中引用 `MS.Microservice.Localization`，调用 `services.AddPlatformResources()` 后注入 `IStringLocalizer<T>`。将资源标记类型 `T` 与 `T.resx`、`T.zh-CN.resx` 放在相同命名空间对应的目录中。

Web 宿主引用 `MS.Microservice.Localization.AspNetCore`，使用以下默认配置即可支持英文和简体中文。

```csharp
using MS.Microservice.Localization.AspNetCore;

builder.Services.AddPlatformLocalization(builder.Configuration.GetSection("Localization"));
var app = builder.Build();
app.UsePlatformLocalization();
```

在 `appsettings.json` 中配置，或用环境变量 `Localization__Enabled=false` 关闭。修改后需要重启宿主。

```json
{
  "Localization": {
    "Enabled": true,
    "DefaultCulture": "en-US",
    "SupportedCultures": ["en-US", "zh-CN"]
  }
}
```

省略配置时默认启用。关闭后不再按请求头切换语言，也不替换通用 5xx 标题。RESX 和 `IStringLocalizer<T>` 仍可使用，直接查找资源时沿用宿主界面语言。

在异常处理中间件前调用 `UsePlatformLocalization()`。请求头 `Accept-Language: zh-CN` 选择简体中文，缺少请求头或无法匹配时回退到 `en-US`。使用 `LocalizedErrorResults.ToProblem` 时，4xx 原始标题及明细必须可公开，资源缺失时会直接使用这些内容。
