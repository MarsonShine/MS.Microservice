# 第五批模块验收：通知续页、死信重放与遥测注册

2026-12-01，Windows，.NET SDK 11.0.100。本轮基线为 `f5619da`。

## 收件箱翻页为什么改用位置

用户按每页两封向下阅读时，第一页显示 C、B。此时新通知 D 插入顶部，跳过两条会再次读到 B。新增的 `ListByCursorAsync` 保存第一页最后一封 B 的创建时间和 Id，下次只取严格排在 B 之后的条目。已有 `ListAsync` 和按偏移量读取的 HTTP 接口继续可用。

Lab 的 `GET /api/lab/tools/notifications/inbox/page` 从登录身份取得 owner，将游标和页大小传给收件箱。收件箱校验游标所属用户，再使用既有文件扫描和预算检查，统计当前总数与未读数，按同一个时间与 Id 比较器筛出候选通知。仅在还有候选时，用本页最后一封生成下一页的游标。游标不依赖锚点文件存续，也不冻结后续扫描的数据。[设计思路、实现路径与前后代码](../../../src/MS.Microservice.Notifications/docs/local-inbox-design.md#按通知位置续页) · [公共接口与 HTTP 验收](../T-B5-NOTIFICATIONS/summary.md)

## 三个模块的结果

| 模块与提交 | 行为与验证 |
| --- | --- |
| Notifications · `0c68f37` | 完整模块 87 项通过，Lab 通知 API 和 Swagger 定向测试 16 项通过。覆盖同时间戳、跨用户/无效游标、锚点被清理和已读统计更新。 |
| Messaging.SelfManaged.EFCore · `f2c25c8` | 旧版给坏 JSON、退役契约和不匹配事件 Id 的重放请求返回成功。现在先反序列化并验证原信封，再对同一份死信做条件更新，拒绝时保留诊断，修正后可重放。Messaging 解决方案 167 项通过，12 项依赖容器的测试跳过。[运维示例与代码对照](../../../MS.Microservice.Messaging/docs/outbox-replay.md) · [可控并发回归](../T-B5-SELFMANAGED/summary.md) |
| Observability · `539ee58` | 同一服务集合注册两遍后，单个 span 和单个指标原来各发送两次，修复后各发送一次。首次有效配置决定本模块的管线，两个独立容器分别创建和释放自己的追踪源。15 项通过；导出使用真实 OTLP SDK 和进程内 HTTP 接收端。[注册前后与生命周期](../../../src/MS.Microservice.Observability/README.md#重复注册与追踪源的寿命) · [模块验收](../T-B5-OBSERVABILITY/summary.md) |

## PostgreSQL 死信重放

在独立的回环 PostgreSQL 15.18 数据库中，通过公开工作单元持久化两条消息，再分别将正文改为无效 JSON、将契约改为未注册版本。使用 Npgsql 10.0.0 从运维接口重放，两次都返回 `InvalidState`，逐字段比较均与原死信一致。

将两条消息修复后，针对每条消息创建四个独立 DI 作用域与数据库连接，在实际条件更新前同步放行。每轮各得 1 个 `Accepted`、3 个 `InvalidState`。两行最终均为 `Pending`，保留了原 Id、正文和 UTC ticks，尝试次数归零，错误与完成时间清空。本次实库验收终点是重新入队，没有启动 RabbitMQ 或声称消息已经投递。

## 合并验收

`dotnet build MS.Microservice.slnx --no-restore -c Release -m:3` 成功。设置 `RUN_MEDIA_FFMPEG_TESTS=true` 并启用独立回环 Redis 后，执行 `dotnet test MS.Microservice.slnx --no-build -c Release -m:1`。49 个测试项目共 4,018 项，**3,910 通过、0 失败、108 跳过**。Lab 游标测试还单独复跑通过，按实际发布时间与 Ordinal Id 计算期望顺序，覆盖同一时钟刻度的情况。

Notifications、Messaging.SelfManaged.EFCore 和 Observability 的 .NET 11 包均与本轮起点做了 SDK 公开 API 比较，允许兼容新增并检查参数名，三个包全部通过。MkDocs 严格构建和全站链接检查通过：391 篇文档全部进入目录与搜索索引，394 个 HTML 文件，0 个错误。
