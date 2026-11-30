# 停机期间就绪探针的响应验收

2026-11-30 在 Windows、.NET SDK 11.0.100 和 ASP.NET Core TestServer 上验证，基线为 `481ce26`。测试经公开的 `MapPlatformHealthChecks` 映射发送 GET 请求；探针通知测试已进入后，测试调用 `app.Lifetime.StopApplication()`，随后允许探针返回。这个顺序由两个任务完成信号控制。[端点与时序图](../../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/health-checks.md#探针执行期间收到停机信号)

| 探针结果及响应写入器 | 基线实际响应 | 修复后响应 |
| --- | --- | --- |
| Healthy，默认写入器 | HTTP 200 | HTTP 503，`reason=stopping` |
| Degraded，自定义写入器 | HTTP 200 | HTTP 503，`reason=stopping`，自定义写入器调用 0 次 |
| Unhealthy，自定义写入器 | HTTP 503，正文为 `Unhealthy` | HTTP 503，`reason=stopping`，自定义写入器调用 0 次 |

```powershell
# 基线代码加新回归用例
dotnet test MS.Microservice.AspNetCore/test/MS.Microservice.AspNetCore.Tests -c Release --filter FullyQualifiedName~StoppingDuringAProbeTakesPriorityOverTheReport --logger 'console;verbosity=normal' -p:NuGetAudit=false
# 修复后完整模块
dotnet test MS.Microservice.AspNetCore/MS.Microservice.AspNetCore.slnx -c Release -p:NuGetAudit=false --verbosity minimal
```

基线定向测试 3 项失败。修复后完整 Release 测试通过 120 项，失败和跳过均为 0。既有用例同时检查请求前已停机时跳过探针、调用方取消传递、依赖状态映射、存活检查及全局限流和超时豁免。[TestServer 用例](../../../MS.Microservice.AspNetCore/test/MS.Microservice.AspNetCore.Tests/PlatformHealthChecksTests.cs)

本次检查截止于端点开始生成响应。探针期间的取消仍由请求令牌和各探针超时控制。未验证真实部署平台上的流量摘除用时。
