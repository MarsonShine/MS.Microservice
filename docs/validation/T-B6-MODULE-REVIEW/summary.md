# 第六批模块检查：事务所有权、死信列表和 S3 协议

检查从 `b23605a` 开始。集成期间主分支另行纳入了依赖更新 `4615656`，本批代码在该提交之上整合。验收环境为 Windows、.NET SDK 11.0.100。

## 如何判断问题值得修

| 入口 | 业务上应该发生什么 | 修复前观察到什么 |
| --- | --- | --- |
| 两个 SqlSugar 仓储共用一个客户端执行嵌套工作单元 | 外层报错后，两个仓储写入的数据都应回滚 | SQLite 中内层一返回，物理事务就已结束。外层随后报错，数据库仍有两行 |
| 运维请求列出一个待处理的 Wolverine 死信 | 只要还有待处理记录，第一页就应显示一项 | 旧实现先让数据库取一页，再从这一页排除已安排重放的记录。被排除的记录可能占满整页 |
| 宿主用自定义 HTTP 端点读取 S3 对象并生成 GET URL | 签名 URL 应使用该对象端点的协议、端口和路径 | 普通 GET 使用 HTTP，签出的 URL 却使用 HTTPS；真实 SDK 还会把缺少长度头的 HEAD 响应表示为长度 0 |

## Storage.S3

`9c6d0fd` 使用 SDK 为当前桶与对象解析的端点协议来签名，AWS 默认端点仍使用 HTTPS。对 HEAD 响应直接检查长度头：明确的 `Content-Length: 0` 表示空对象，缺少该头时报告元数据不完整。基线上的两个公开入口用例均失败；修复后完整 S3 Release 测试 29 项通过。回环接收器验证了真实 SDK 的签名、非默认端口、`/gateway` 路径和取回的内容，没有连接真实 AWS 或 MinIO。[请求前后对照](../../../src/MS.Microservice.Storage.S3/docs/s3-file-storage-design.md#缺失与签名-url) · [模块验收](../T-B6-STORAGE/summary.md)

## SqlSugar

`6b616cd` 让两个仓储根据当前物理事务识别同一工作单元。内层成功只结束本层，内层失败会标记整笔事务只能回滚。最外层负责真正提交或回滚。在 PostgreSQL 15.18 两个独立测试库中，观察连接在内层成功后均看到 0 行，外层成功后看到同一事务写入的 2 行，外层抛错后仍为 0 行。SQLite 另验证初次异步解析 ADO、外部事务，以及延迟外键拒绝提交后在原事务中修正或回滚。完整 Persistence 方案 56 项通过、0 跳过。[调用时序与关键代码](../../../MS.Microservice.Persistence/docs/sqlsugar-nested-transactions.md) · [模块验收](../T-B6-SQLSUGAR/summary.md)

## Wolverine

`2041ba6` 修正了原生死信读模型。假设消息 A 已申请重放，B 在两个队列失败，C 在一个队列失败。请求一条记录时，应看到 B，而 B 的两个投递目的地只占一个名额。新的 PostgreSQL 查询先排除已申请重放的投递，再按逻辑消息 Id 合并，最后取 `limit` 条摘要。列表不读取消息正文。

拿列表中的标识申请重放时，资格检查读取同一 Id 的状态和契约；没有异常详情的合法死信也可处理。实际标记和后续重新投递仍由 Wolverine 管理。在 PostgreSQL 15.18 的默认与自定义 schema 中验证了列表及重放结果。预检与原生置位是两个操作，不能从本次结果推断并发操作员只会收到一次 `Accepted`。[分页示例、SQL 与重放资格](../../../MS.Microservice.Messaging/docs/wolverine-dead-letter-list.md) · [模块验收](../T-B6-WOLVERINE/summary.md)

完整 Messaging Release 通过 167 项，失败 0 项；默认跳过 13 个需外部依赖的测试条目。新增 PostgreSQL 用例已用隔离实库和 Wolverine 生成的表结构单独执行；本轮未运行 Docker/RabbitMQ 故障恢复矩阵。

## 公开 API

用同一 SDK 分别打包基线和本批的 SqlSugar、Wolverine、Storage.S3，以旧包作为 `PackageValidationBaselinePath` 启用 SDK 验证，并开启参数名检查。三个包均通过 `net11.0` 公开 API 对比。这个结果用于检查本次改动，运行时行为由各模块用例验证。

## 合并后的验收

在 `2041ba6` 上执行 `dotnet build MS.Microservice.slnx -c Release --no-restore -m:3`，0 警告、0 错误。随后用同批产物启用了 FFmpeg 和独立回环 Redis 7.0.15，串行运行全解 Release 测试。三个改动包在集成树中单独复跑，SqlSugar 30/30、Wolverine 22/22、Storage.S3 29/29 均通过。

首次全解运行中，多个测试进程无法在系统临时目录创建文件夹，共有 665 项失败。将进程的 `TEMP` 和 `TMP` 指向工作树内可写的 `artifacts` 临时目录后，先前两个建目录失败的用例均通过，再执行 `dotnet test MS.Microservice.slnx -c Release --no-build -m:1`。最终 49 个测试项目共 4,033 项，**3,910 通过、14 失败、109 跳过**。剩余失败来自本轮未改动的两个模块：

- Documents.Rendering 有 11 个浏览器渲染用例失败。观察到 HTML worker 超时；改用本机 Chrome 的定向复测也未通过，报浏览器进程提前关闭。具体启动失败原因尚未确定。
- Notifications 有 3 个 SMTP TLS 用例失败，证书导入时报 `CryptographicException` 拒绝访问。

文档站使用集成分支锁定的依赖构建。严格构建与全站检查覆盖 398 篇文档、401 份 HTML，首页和搜索均包含全部文档，站内链接检查 0 错误。
