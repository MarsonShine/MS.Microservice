# URL 段 API 版本控制

客户端始终在业务 URL 中写明版本。Reference 接受 `/api/v1/profiles`。已认证客户端访问省略版本段的 `/api/profiles` 和尚未提供的 `/api/v2/profiles` 都返回 404。Reference 与 Lab 在启动时读取 `Http:ApiVersioning:Enabled`，默认使用原有的 v1 字面量路由。

## 宿主如何声明版本

启用开关后，两个宿主都调用 `AddPlatformApiVersioning`。组件把版本读取器设为 `UrlSegmentApiVersionReader`，注册 MVC 版本约定与版本化 ApiExplorer。模板 `v{version:apiVersion}` 中的 `v` 是路径前缀，版本约束解析后面的参数。自定义宿主可以通过注册方法的委托添加自己的 MVC 约定。[URL 段规则](https://dotnet.github.io/aspnet-api-versioning/aspnet-core/how-to/version-by-url.html)

Reference 先在根路由组上设置启用的限流和请求超时策略，再把 profiles、orders、roles、me 和 audit 挂到 v1 子组。创建响应仍使用带 v1 的资源地址，重放返回原响应的状态、正文与 Location。运维消息使用同一组 HTTP 策略和专属授权，健康探针单独映射。[Reference 宿主](../../../../samples/Reference/MS.Microservice.Reference.Web/ReferenceHost.cs)

Lab 的版本约定识别控制器上的 `api/v1/[controller]` 模板，为其声明 1.0 并改用 URL 版本参数。Account、Demo、Orders 和 User 使用这个模板。其他 API 控制器标记为版本中立，工具端点沿用原来的路径与授权。开关关闭时，MVC 直接使用控制器声明的字面量路径。[Lab 控制器约定](../../../../samples/Lab/MS.Microservice.Lab/Hosting/LabApiVersionConvention.cs)

## 从路由到 OpenAPI

同一份版本元数据决定请求能否匹配，以及文档中出现哪条路径。

<div class="diagram-scroll" markdown="1" role="region" aria-label="API 版本路由与文档分组图，可横向滚动" tabindex="0">

```mermaid
flowchart TD
    A["Reference 业务路由组或 Lab 控制器"] --> B["声明支持 v1"]
    B --> C["路由匹配 URL 版本段"]
    C --> D["匹配 v1 后执行端点策略"]
    B --> E["ApiExplorer 按版本分组并替换路径参数"]
    E --> F["SwaggerGen 生成 v1 文档"]
    E --> G["Swagger UI 列出各组文档"]
```

</div>

ApiExplorer 使用 `'v'VVV` 生成组名，并把模板中的版本参数替换成可请求的值。Lab 的 `/swagger/v1/swagger.json` 因此展示具体的 v1 路径，也包括版本中立的工具接口。Swagger UI 以页面所在路径为基准生成文档链接。版本列表在浏览器请求 UI 配置时枚举，覆盖注册中间件之后映射的 Minimal API。自定义 `RoutePrefix` 会同时移动 UI 和对应的 JSON，Bearer 安全定义继续由 Swagger 配置控制。[Swagger 模块](../../../../src/MS.Microservice.Swagger/README.md)
