# 本地收件箱游标续页验收

基线 `f5619dab3e9c85933c01be5db6bdc4951c99147c`，Windows，.NET SDK 11.0.100，Release。验收覆盖公开组件 `LocalNotificationInbox.ListByCursorAsync` 和 Lab 的 `GET /api/lab/tools/notifications/inbox/page`。[设计、数据流与前后代码](../../../src/MS.Microservice.Notifications/docs/local-inbox-design.md#按通知位置续页)

| 验收 | 结果 |
| --- | --- |
| 原 offset 行为 | 写入 A、B、C，第一页得到 C、B。插入 D 后，以 `skip=2` 读第二页实际得到 B、A。 |
| 新 HTTP 契约的负对照 | 原宿主对新路由返回 404，预期 200，定向回归 1 项失败。 |
| 同一公开 HTTP 用例 | 首次返回 C、B；新增 D，标记 C 已读，使用游标只返回 A，当前全箱 4 封、3 封未读。错 owner、无效值及显式空游标返回 400，匿名用户携带有效游标仍返回 401。 |
| 组件边界 | 同刻通知按 Id 倒序，跨实例续读、移除已读过的锚点、新增较早通知、末页及空页均有断言。整箱条数、字节预算和边界之前的损坏正文照常报错。 |
| 完整 Notifications Release | 87 通过，0 失败，0 跳过。包含原 offset、读回执、回环 SMTP、短信和模板测试。 |
| Lab 通知 HTTP、Swagger | 16 通过，0 失败，0 跳过。新端点和原有 `inbox?skip=...` 两种响应均已从 HTTP 回读。 |

```powershell
dotnet test test/MS.Microservice.Notifications.Tests/MS.Microservice.Notifications.Tests.csproj -c Release
dotnet test test/MS.Microservice.Lab.Tests/MS.Microservice.Lab.Tests.csproj -c Release --filter "FullyQualifiedName~NotificationToolsApiTests|FullyQualifiedName~ToolDemoSwaggerTests"
```

Markdown 预览已检查分组示意图、A 至 D 的次序及本地链接。本功能在现有目录与回执上完成查阅；计数和内容反映各次实际扫描，不代表多次读取之间的事务快照。
