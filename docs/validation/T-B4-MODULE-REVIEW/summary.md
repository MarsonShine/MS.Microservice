# 第四批模块正确性验收

本轮从 `481ce26` 开始，检查 Media 的指定音轨裁剪、Logging 的 NLog 分级路由，以及 ASP.NET Core 就绪端点的停机响应。开发与验收环境为 Windows、.NET SDK 11.0.100。

## 模块结果

| 模块 | 原先的行为 | 修复与可复查证据 |
| --- | --- | --- |
| Media · `7846c1b` | 第二条音轨晚于容器 1 秒开始。从轨内起点截取 0.3 秒得到空输出；从轨内 1.1 秒截取时，样本数正确，音调却来自错误片段 | 先将所选轨的首个解码样本作为裁剪时间零点。真实 FFmpeg 7.1.1 对两个片段均输出 14,400 个样本，音调分别为 440 Hz 与 880 Hz。保留未剪整轨的时间戳行为。[时间轴和代码](../../../MS.Microservice.Media/docs/video-assets.md#从延迟开始的音轨截取片段) · [模块验收](../T-B4-MEDIA/summary.md) |
| ASP.NET Core · `a978034` | 一个就绪请求开始后宿主进入停机，探针随后返回 Healthy 或 Degraded，旧端点仍写 200。自定义写入器也可能得到过期报告 | 开始生成响应前再次核对停机令牌，返回 503 和 `reason: "stopping"`。覆盖三种报告；探针仍沿用请求取消与自己的超时。[响应时序](../../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/docs/health-checks.md#探针执行期间收到停机信号) · [模块验收](../T-B4-ASPNETCORE/summary.md) |
| Logging.NLog · `14a6aad`、`e5415f0` | 宿主级别设为 Info 时，原来的全表改写使 Error 告警目标收到普通 Info，并使原先只拦截低级别的 final 规则吞掉某些 Error | 适配器在 XML 路由前应用宿主下限，保留目标级别、类别与 final 条件。通过实际 ILogger 写入 NLog 内存目标，覆盖重复配置和 XML 重新加载。[路由与五种事件对照](../../../MS.Microservice.Logging/docs/design.md#nlog-最低级别与目标路由) · [模块验收](../T-B4-LOGGING/summary.md) |

## 模块验证

Media 及 Inference 合计 392 项通过、64 项跳过；运行时设置 `RUN_MEDIA_FFMPEG_TESTS=true`。跳过项依赖本机未配置的推理模型或 Python 环境。Logging 解决方案 48 项全部通过，ASP.NET Core 解决方案 120 项全部通过。日志测试验证路由到达哪个目标，没有向生产日志端点发送数据；就绪端点使用 TestServer，没有测量集群摘流所需时间。

普通 XML 重载还覆盖了配置激活期间的实际投递：在较早注册的变更回调里写入 Debug，目标不会收到这条日志。连续两次重载分别验证了宿主 Info 下限与 XML 更严格的 Warn 下限，以及运行时变量和相对 include 的监视范围。如果外部配置显式把原生全局阈值调低，较早的原生回调仍有短暂写入窗口。[使用边界与示例](../../../MS.Microservice.Logging/docs/design.md#配置下限时的几个边界)

## 包兼容性

使用同一 .NET 11 SDK 将基线 `481ce26` 的 Media、AspNetCore 和 Logging.NLog 分别打包，与本轮最终程序集进行 SDK 包验证。三项公开 API 比对均通过，启用了参数名检查。这里使用的是本轮起点；仓库 CI 对历史 `net10.0` 基线的检查属于另一份契约。

## 全解与文档验收

在 `e5415f0` 上先执行 `dotnet build MS.Microservice.slnx --no-restore -c Release -m:3`，结果为 0 警告、0 错误。启用真实 FFmpeg 和独立的回环 Redis 7.0.15 后，运行 `dotnet test MS.Microservice.slnx --no-build -c Release -m:1`。49 个测试项目共 4,005 项，**3,897 通过、0 失败、108 跳过**。Redis 实例退出前的键数为 0。

前一次集成运行在 `14a6aad` 上有 1 项 JPEG→PDF 测试失败。单独复测该方法的两个图像格式均通过，最终全解也通过；首次失败原因未确定。两次运行之间没有修改 Documents.Rendering 的代码或测试。

MkDocs 严格构建及渲染链接检查通过，两个首页和搜索索引均覆盖 386 篇文档。NLog 的两条示例日志及可展开的 XML 重载说明已在生成的 HTML 中核对。
