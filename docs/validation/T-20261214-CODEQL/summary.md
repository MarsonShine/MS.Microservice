# 2026-12-14 首次 C# CodeQL 告警处理

[首次扫描](https://github.com/MarsonShine/MS.Microservice/actions/runs/49234558566) 对应远端 `076c930`。下表记录 6 条告警的本地处理。没有添加扫描排除项、压制规则或手动关闭告警。GitHub 是否判定已修复，仍需扫描包含这些改动的版本。

| 告警 | 核查与处理 |
| --- | --- |
| [1](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/1) 消息重放 | 原日志直接使用外部失败标识。现在只记录重放结果、固定的存储类别和解析后的 GUID。消费者名称仍用于查询，不再进入日志。日志字段由 FailureId 改为 Store 和 MessageId。 |
| [2](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/2) Lab 工具 | 用服务端路由模板、状态码和异常类型替代请求路径和异常对象。保留原有 ProblemDetails 响应。回归测试检查日志状态与异常参数。 |
| [3](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/3) 本地文件 | 原有 StoredFileKey 已限制字符和长度。读、写、元数据和删除现在共用路径解析，先校验完整键，再从文件名构造存储路径。非法输入仍会被拒绝。 |
| [4](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/4) ZIP | 原有条目分段与目录检查仍有保护作用。现在对规范化目标直接做带目录分隔符的严格前缀检查，只接受暂存目录的子路径。保留链接、冲突、配额和发布检查。 |
| [5](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/5) SMTP 测试 | 告警位于回环测试服务器。握手由服务器配置决定，STARTTLS 模式要求先完成 EHLO 和升级协商，再进入加密邮件会话。生产 SMTP 客户端未改动。 |
| [6](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/6) Lab 登录 | 原实现校验了密码，但查询和登录均未拒绝已禁用用户。分开传输格式校验与身份验证，拒绝已禁用账号，凭据验证通过后才签发令牌。账号查询传递请求取消令牌。覆盖禁用账号、错误密码和正常登录。 |

## 本地验收

使用 SDK 11.0.101，沿用[本机测试宿主和输出目录设置](../T-20261214-AUDIT/summary.md#全解复验)。将 IDE0011、IDE0055 两类排版警告按消息输出。首次构建中 SMTP 协商的读取结果触发 CS8604，补充显式断开连接检查后重建。命令和结果见下表，原始日志及 TRX 在本地 `artifacts/codeql-1214/`。

| 检查 | 结果 |
| --- | --- |
| `dotnet build --no-restore -c Release` | PASS，0 错误 |
| `dotnet test <项目> --no-build -c Release --logger trx` | PASS，Core 1,146 项、Lab 458 项、Messaging.SelfManaged 61 项、Notifications 90 项通过。Lab 跳过 15 项。共 1,755 项通过、0 项失败。 |

本机未安装 CodeQL CLI，未做本地 CodeQL 复扫。本地验收时尚未推送，远端扫描结果对应旧版本。

## 推送后复核

GitHub 对 [f257fa5 的 C# 扫描](https://github.com/MarsonShine/MS.Microservice/actions/runs/49240743259) 将原 6 条告警全部标为已修复，但同一处文件删除又出现 [告警 7](https://github.com/MarsonShine/MS.Microservice/security/code-scanning/7)。因此第 3 项仍需跟进。保留完整键校验，改用带末尾分隔符的存储根目录，对规范化后的绝对路径执行序号前缀检查。Core 和 Lab 分别执行 `dotnet test <项目> -c Release --no-restore`，1,604 项通过、15 项跳过、0 项失败。

[dotnet-ci](https://github.com/MarsonShine/MS.Microservice/actions/runs/49240744069) 在 API 兼容性检查报告 PKV006。固定基线 `883b907c` 目标为 net10.0，推送前的 `076c930` 和本轮均为 net11.0。未修改基线或压制诊断。文档站发布通过。
