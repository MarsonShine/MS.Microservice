# Dashboard 状态窄查询验收

2026-12-01，基线 `bfa72a5`，Windows，.NET SDK 11.0.100。范围为 Tasks 的可选状态读取契约、EF Core 投影及 Dashboard 三个只读 HTTP 入口。

## SQL 负对照

使用 ASP.NET Core TestServer、SQLite 和 EF 的 `DbCommandInterceptor`。提交含 128 KiB 文本的 JSON 任务，领取并成功完成，再通过浏览器所用的 HTTP 路由查询。拦截器只观察实际执行的 SELECT。

| HTTP 请求 | 旧版对 Jobs 的读取 | 修改后的 Jobs 查询 |
| --- | --- | --- |
| 带状态筛选的列表 | 取得含 PayloadJson 的完整任务 | 只选择状态字段 |
| 单任务详情 | 取得含 PayloadJson 的完整任务 | 只选择状态字段 |
| 执行历史 | 为检查存在性取得含 PayloadJson 的完整任务 | 使用带 Scope 和 Id 条件的 EXISTS |

基线运行聚焦用例时，三个针对 SQL 的断言均失败。修改后，三个 Jobs 查询均未选择 `PayloadJson` 或 `AttemptToken`。普通 `IJobStore.GetAsync` 和 `ListAsync` 均能读回原始 JSON。历史接口仍通过原有存储读取尝试记录。

## HTTP 兼容性与 Release 验收

另外注册仅实现 `IJobStore` 的宿主替代存储，提供同一任务和同一尝试历史。对两个宿主分别请求列表、详情与历史，三对 HTTP 响应的 JSON 文本完全一致。已有面板测试继续覆盖 Scope、K+1 窗口、404、状态操作与 Coravel 注册计划。

```powershell
dotnet restore MS.Microservice.Tasks/MS.Microservice.Tasks.slnx --configfile nuget.config
dotnet test MS.Microservice.Tasks/MS.Microservice.Tasks.slnx -c Release --no-restore
```

完整 Release 通过 42 项，失败 0，跳过 0，其中 Tasks 31、Dashboard 8、Messaging 3。MkDocs 严格构建通过，在 Edge 的 1100 px 和 390 px 预览中，图内两条读取路径都指向同一响应，五个节点及箭头均在图面内。未执行生产数据库吞吐、网络或内存基准测试。[查询路径与关键代码](../../../MS.Microservice.Tasks/docs/dashboard-design.md#面板刷新时数据库需要返回哪些列)
