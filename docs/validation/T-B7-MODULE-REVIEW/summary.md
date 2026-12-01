# 第七批模块检查与验收

基线为 `bfa72a5`，Windows、.NET SDK 11.0.100。本轮检查 SMTP 发送、Lab 事件存储、题目生成和任务面板的公开入口。

| 模块 | 修改前可观察到的行为 | 修改后与验证 |
| --- | --- | --- |
| Notifications.Email · `14efdb7` | 同一邮箱写成 `Sender@bücher.example` 可发送，写成 `Sender@xn--bcher-kva.example` 却在连接前被拒绝 | 校验时先统一域名表示。真实回环 SMTP 服务器收到相同的 ASCII 信封地址；To、Cc、Bcc 的投递行为和独立显示名约束均有断言。[代码与地址示例](../../../src/MS.Microservice.Notifications/docs/email-and-templates-design.md#为什么同一邮箱的两种写法都能发送) |
| Lab.EventSourcing · `9904d61` | A 流追加失败，调用方用同一上下文写 B 时，EF 会再次尝试保存 A 的残留事件 | 只在失败时解除本批新事件的跟踪。SQLite 核实回滚后 A 保持为空；PostgreSQL 两次真实并发争用中，失败方随后均成功追加 B 的版本 1。[事务和跟踪器的区别](../../Event-Sourcing-Order-Controller-Example.md#追加失败后复用同一上下文) · [模块验收](../T-B7-EVENTSTORE/summary.md) |
| AI.QuestionGeneration · `3cb1397` | Review 和 Repair 收到的候选 JSON 只有蓝图 Id、题型。即使评审同时报告错误，高分 Accept 也可能让候选进入结果 | 两个请求均按实际题型写出候选字段。Accept 仍要通过评分和阻断问题检查；可修复错误进入 Repair 与复审。完整 AI 方案 254 项通过，使用受控聊天响应。[短答题的完整路径](../../../MS.Microservice.AI/src/MS.Microservice.AI.QuestionGeneration/docs/ARCHITECTURE.md#短答题从请求到准入) · [模块验收](../T-B7-QUESTIONS/summary.md) |

## 新能力：面板按需读取任务状态

提交 `79bfbe8` 为任务存储增加可选的状态读取能力。调度器执行任务需要完整参数，面板刷新只需要状态。以前两条路径都用 `IJobStore` 取得完整任务。HTTP 不返回参数，数据库却已把 `PayloadJson` 读进内存。回归用例用 128 KiB 的实际参数执行一个任务，再从面板访问列表、详情、执行历史，基线三条路径的 Jobs 查询都读取了正文列。

面板现在从当前 `IJobStore` 实例探测可选的 `IJobStatusReader`。内置 EF 存储在 SQL 中投影展示所需字段；历史接口先用 `EXISTS` 检查任务属于当前 Scope，再查询尝试明细。旧存储沿用现有方法，执行器继续读取整份参数。这样可以在不要求宿主更换存储接口的情况下减少轮询读取的数据量。测试核对了真实 SQLite SQL 以及新旧两条路径返回的 HTTP JSON；没有测量生产吞吐量。[接口设计、实现路径与前后代码](../../../MS.Microservice.Tasks/docs/dashboard-design.md#面板刷新时数据库需要返回哪些列) · [模块验收](../T-B7-DASHBOARD/summary.md)

## SMTP 回归与环境边界

通过公开 `SmtpEmailSender.SendAsync`，对 Unicode、ASCII 编码及混合域名标签分别发送一封含 To、Cc、Bcc 的邮件。基线 1 项通过、2 项因地址被拒绝而失败。修复后三项及既有非法邮箱检查全部通过，回环服务器未声明 SMTPUTF8。完整 Notifications 测试在本机 Windows 上为 87 项通过、3 项失败。三项失败均发生在 TLS 测试的证书准备阶段，`X509CertificateLoader.LoadPkcs12` 导入临时证书时返回“拒绝访问”；本轮没有更改证书校验或认证策略。

## 包与文档验收

将基线 `bfa72a5` 与集成提交 `79bfbe8` 的 Notifications、AI.QuestionGeneration、Tasks、Tasks.EFCore、Tasks.Dashboard 分别打包，用 .NET SDK 11.0.100 的包验证逐个对照，允许兼容新增并检查现有参数名。五个包均通过，各自生成 SDK 验证完成标记。Lab 事件存储属于示例适配器，其事务语义以 SQLite 和 PostgreSQL 回归验证。

Tasks 解决方案 Release 42 项全部通过，含 Dashboard 8 项。原有存储实现返回的三份面板 JSON 与使用状态投影时逐字相同。MkDocs 严格构建和全站检查覆盖 402 篇文档、405 个 HTML 文件，全部文章进入搜索索引，0 个站内链接错误。

## 全解运行结果

在 `79bfbe8` 上执行 `dotnet build MS.Microservice.slnx -c Release --no-restore -m:3`，0 警告、0 错误。临时目录设在工作树的 `artifacts` 下，启用真实 FFmpeg 和独立回环 Redis 7.0.15，再执行 `dotnet test MS.Microservice.slnx --no-build -c Release -m:2`。49 个测试项目共 4,051 项，**3,928 通过、14 失败、109 跳过**。Redis 退出前键数为 0。

失败来自 Documents.Rendering 的 11 个浏览器渲染用例和 Notifications 的 3 个 SMTP TLS 证书用例。前者包含 HTML worker 超时；后者在证书准备时被拒绝访问。两类问题在[上一轮](../T-B6-MODULE-REVIEW/summary.md)也有记录。本轮新增回归均通过，未验证线上模型质量、生产数据库吞吐或 SMTP 公网送达。
