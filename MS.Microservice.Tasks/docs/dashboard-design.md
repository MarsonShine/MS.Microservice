# 面板的宿主边界与计划观察

面板的 HTTP 层只投影 `IJobStore`，不参与领取、执行或数据库事务。任务 Scope 由宿主回调从认证上下文取得，放入当前请求状态，全部读取和操作都使用同一值。详情和历史在返回前核对任务归属，未知和其他 Scope 的 ID 均不可见。

默认授权策略作用于整组 API，控制和计划查看可以再叠加独立策略。防伪检查使用 ASP.NET Core `IAntiforgery`；session 生成与身份、Cookie 绑定的令牌，POST 验证后才调用存储。宿主保留防伪配置所有权，HeaderName 不可为空。API 返回 `no-store`，不暴露载荷或执行令牌。

页面、样式和脚本使用嵌入资源，由同一路由组返回，不依赖宿主 wwwroot。挂载入口补齐末尾斜杠，静态资源与 API 均用相对 URL，兼容 PathBase。页面默认跟随宿主授权；AllowAnonymousShell 只开放固定空壳及静态资源。CSP 仅允许同源脚本、样式和连接，所有服务器数据用 textContent 写入 DOM，不拼入 HTML 或脚本。

面板数据使用组件自己的 Web JSON 契约，避免宿主修改属性命名或枚举格式后使内嵌页面失效。它不修改宿主全局 JSON 选项。Bearer 令牌只在脚本闭包内保留，防伪 Cookie 仍由 ASP.NET Core 管理；pagehide 清空连接，浏览器从页面缓存返回时重新认证。

异步读取绑定连接版本，切换身份会中止旧请求并清空输入、详情、列表和统计；迟到响应不能重新填充旧身份数据。详情请求另有递增序号，避免快速选择多个任务时较早响应覆盖新选择。刷新串行化并合并重复刷新需求，变更操作后恢复按钮状态；界面允许操作不替代服务器的权限、防伪和状态检查。

任务列表取 K+1 条记录判断是否还有更早任务。统计基于返回窗口，明确保留可见范围。任务状态竞争仍由存储处理：按钮显示只是提示，旧页面上的操作可能返回 409，UI 应刷新。

## 面板刷新时，数据库需要返回哪些列

假设一个订单报表任务有 128 KiB 的 JSON 参数，执行结束后只留下一个短结果引用。面板每五秒刷新一次，操作者想看的是任务状态、进度和结果引用。过去列表先取完整快照，再生成对外的 `DashboardJob`。

```csharp
var jobs = await store.ListAsync(Scope(context), state, count + 1, context.RequestAborted);
return Data(new { Items = jobs.Take(count).Select(DashboardJob.From), HasMore = jobs.Count > count });
```

旧版 SQLite 查询已包含 `PayloadJson`。因此浏览器收到的响应虽然很小，从数据库到应用仍会读取这份正文。单个任务允许 256 KiB UTF-8 正文，面板最多展示 200 项；若本次查询的 201 项全部达到上限，仅正文就有 **50.25 MiB**。这是容量上限推算。

现在从当前作用域解析实际使用的 `IJobStore`。存储实现了可选的 `IJobStatusReader` 时，面板可请求状态窗口、一个任务的状态，以及指定 Scope 中的存在性检查。内置 EF 存储在数据库查询中先投影再取回数据。

```csharp
return await query.OrderByDescending(entry => entry.CreatedAtUtcTicks).ThenBy(entry => entry.Id)
    .Take(take).Select(select).ToArrayAsync(cancellationToken);
```

列表路径传入 `SelectStatus`，只选择状态界面所需的字段。普通业务调用 `IJobStore.ListAsync` 时使用完整快照投影。两个入口共用 Scope、状态、排序和条数规则。

```mermaid
flowchart TD
    A["面板请求任务列表"] --> B{"当前 IJobStore 实现 IJobStatusReader？"}
    B -->|是| C["ListStatusAsync：先选择状态字段"]
    B -->|否| D["ListAsync：读取原有任务快照"]
    C --> E["DashboardJob：按相同字段生成 JSON"]
    D --> E
```

是否使用窄查询由当前存储实例决定。宿主替换或包装 `IJobStore` 后，面板继续使用它；旧存储无需新增方法。两条路径都显式映射为 `DashboardJob`。[状态契约](../src/MS.Microservice.Tasks/IJobStatusReader.cs) · [EF Core 投影](../src/MS.Microservice.Tasks.EFCore/EfCoreJobStore.cs) · [面板读取入口](../src/MS.Microservice.Tasks.Dashboard/TaskDashboardEndpoints.cs)

| 请求 | 内置 EF 存储访问 `Jobs` 的方式 |
| --- | --- |
| `GET /api/jobs?state=Succeeded&take=1` | 按 Scope、状态取最近两行的状态字段，第二行只用于判断 `hasMore` |
| `GET /api/jobs/{id}` | 按 Scope、Id 读取一行状态字段，保留进度、结果引用与 UTC 时间 |
| `GET /api/jobs/{id}/attempts` | 先用 `EXISTS` 核对归属，再读取原有执行历史；不存在时仍返回 404 |

存储为每个独立查询使用自己的作用域和 DbContext，调用方的请求取消令牌一直传到底层查询。真实 HTTP 响应对照和 SQL 验收见[回归记录](../../docs/validation/T-B7-DASHBOARD/summary.md)。

Coravel 6.0.2 的公开 IScheduler 提供注册入口，但没有计划枚举。观察器实现同一公开接口，每次先调用原生方法，成功后才记录对应参数或约束。日／周／月、Cron、秒刻度、时区、worker、重叠控制及一次性配置继续交给原生对象；观察器只记录展示信息，不解析 Cron，不执行 When，不保留构造参数或委托闭包。

计划记录用锁保护更新和快照复制，避免并发读取可变集合。目录描述注册时的配置，而不是原生活动任务清单；Once 执行后自动移除、其他代码直接注册或取消计划都不能被该版本的公开接口完整观察。页面必须使用“注册计划”措辞，不展示猜测的活动状态或下一次执行时间。改用带正式枚举接口的 Coravel 版本时，再替换该适配边界。
