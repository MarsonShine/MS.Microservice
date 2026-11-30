# Swagger 注册与路由配置的代码评审

宿主和功能模块都可以调用 `AddPlatformSwagger`。如果第一个调用配置文档标题，第二个配置路由，两份配置都要生效。问题出在另一个动作：旧版每次调用也会安装一遍 SwaggerGen。在旧版程序集上连续调用三次，实际解析出的 MVC 配置含有三个 `SwaggerApplicationConvention`。这笔耗时发生在宿主启动阶段。

## 为什么已经用了 TryAddEnumerable 还会重复注册

> 评审问题：旧代码里的“只添加一次”究竟保护了哪个调用？

```csharp
// 旧版 AddPlatformSwagger 的注册顺序，省略参数校验
services.AddEndpointsApiExplorer();
services.TryAddEnumerable(
    ServiceDescriptor.Transient<IConfigureOptions<SwaggerGenOptions>, ConfigureSwaggerGenOptions>());
services.AddSwaggerGen();
```

`TryAddEnumerable` 检查的是传给它的那一条描述符。下一行 `AddSwaggerGen()` 仍会执行，在其内部再次登记 MVC 约定和生成器相关选项。单看本包的 `ConfigureSwaggerGenOptions` 只有一个，很容易漏掉这个成本。回归测试因此直接读取容器里的 `MvcOptions.Conventions`，并另外检查使用者提供的配置顺序。[重复注册测试](../../../test/MS.Microservice.Swagger.Tests/SwaggerServiceCollectionExtensionsTests.cs)

> 评审问题：既然只需安装一次，为什么不在方法开头直接返回？

```csharp
if (setupAction is not null)
{
    services.Configure(setupAction);
}

if (!services.Contains(PlatformConfigurator))
{
    services.AddOptions();
    services.AddEndpointsApiExplorer();
    services.AddSwaggerGen();
    services.Add(PlatformConfigurator);
}
```

如果第二次调用一进方法就退出，第二个模块的配置会消失。新版先照常登记 `setupAction`，只对下半段安装基础服务的动作去重。`PlatformConfigurator` 是本包复用的一份服务描述符：检查的是**当前集合**里是否有它。另建一个宿主会得到自己的基础服务。宿主自己调用过 `AddSwaggerGen` 也不等于已经装过本包，宿主注册的文档和平台文档可以同时访问。[公开注册入口](../SwaggerServiceCollectionExtensions.cs#L8)

![同一服务集合的两次调用分别保留 first 和 second 配置，同时只安装一次平台基础服务](assets/registration.svg)

同一容器调用 16 次，耗时从 **44.965 降到 8.655 µs**，托管分配从 **36016 降到 9464 B**。单次调用是 2.960 → 2.851 µs。次数是基准显式控制的输入；只注册一次的服务应参考单次这一行。[测量条件与对照组](../../../docs/validation/SWAGGER-THREADING-PERF/summary.md)

## 浏览器如何在子路径下找到文档

假设应用挂载在 `/tenant`，UI 前缀是 `docs/api`，文档名是 `platform`。页面 `/tenant/docs/api/index.html` 能打开，但原来生成的文档地址以斜杠开头。浏览器会从域名根路径发起请求，绕开应用的挂载点。

| UI 脚本给出的地址 | 浏览器实际请求 | 挂在 `/tenant` 的应用 |
| --- | --- | --- |
| `/docs/api/platform/swagger.json` | `/docs/api/platform/swagger.json` | 404 |
| `./platform/swagger.json` | `/tenant/docs/api/platform/swagger.json` | 200，返回平台文档 |

```diff
-SwaggerPathBuilder.BuildJsonEndpoint(prefix, options.DocumentName)
+SwaggerPathBuilder.BuildJsonEndpoint(options.DocumentName)
```

`BuildJsonEndpoint` 现在将文档名编码为一个 URL 路径段，并返回页面相对地址。服务端仍使用 `RoutePrefix` 安装 UI 和 `{documentName}/swagger.json` 路由。显式空前缀把 UI 放在应用根目录，`null`、纯空白或仅含斜杠的配置回退到 `swagger`。[路由构造](../SwaggerPathBuilder.cs) · [中间件配置](../ApplicationBuilderExtensions.cs)

回归测试从真实中间件的 `index.js` 取出 URL，按页面地址解析，再请求解析出的 JSON。覆盖站点根部署、`/tenant` 部署及挂载点下的空前缀。之前路由注册的分配对比测量的是旧版配置流程，不能用于推算此次 URL 修复的性能收益。[浏览器路径回归](../../../test/MS.Microservice.Swagger.Tests/SwaggerServiceCollectionExtensionsTests.cs) · [原有测量条件](../../../docs/validation/SWAGGER-THREADING-PERF/summary.md)

XML 注释加载和 Bearer 安全定义也检查过。前者属于生成器选项配置，后者包含对当前 OpenAPI 文档的引用。这里没有按请求重复加载 XML 的证据，也没有跨文档共享安全对象的需要。[生成器配置](../ConfigureSwaggerGenOptions.cs) · [Bearer 定义](../SwaggerGenOptionsExtensions.cs)
