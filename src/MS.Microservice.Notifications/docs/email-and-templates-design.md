# SMTP 与命名模板设计

使用方式和参数见[组件 README](../README.md)。SMTP 负责单次发送及接受回执；发送任务、重试决策和最终投递反馈由宿主管理。模板只生成字符串，不承担通知调度。

## SMTP 接受与资源释放

每次调用创建独立 MailKit 客户端及 MimeKit 消息，避免共享连接状态。地址必须是单一 mailbox，显示名单独传入；地址头、显示名和主题拒绝 CR、LF、NUL。To、Cc、Bcc 共同构成 SMTP 信封，允许仅有 Bcc；Bcc 不写入发送的 MIME 头。纯文本与 HTML 同时存在时生成 MIME alternative，换行遵循 MIME/SMTP 规则，单一正文可能带末尾 CRLF。

连接默认明确要求 STARTTLS，服务端不支持时失败，不降级。连接即 TLS 使用 `SslOnConnect`；只有显式无 TLS 配置才建立明文连接，且此配置禁止携带认证凭据。证书使用系统默认验证，公开构造器不接受任意证书。凭据配置为普通类，避免 record 自动字符串输出密码；组件不记录凭据。

发送过程有两个需要区分的结果：

| 阶段 | 行为 |
| --- | --- |
| 尚未收到接受响应 | 连接、认证、收件人拒绝、传输或取消异常向调用方传播；释放失败保留原错误 |
| 已收到成功接受响应 | 生成包含 Message-Id、原始服务端响应和接受时间的回执；使用独立有限超时尽力 QUIT、断开并释放 |

接受后的 QUIT 失败、清理超时或调用方取消不再把消息变成发送失败，防止宿主据此重发。MailKit 会容忍部分 QUIT 网络与协议错误，回执不保证收到 QUIT 确认，也不提供清理结果作为业务决策依据。I/O 超时约束客户端等待，调用方 token 覆盖接受前的异步操作。

等待最终接受响应时断线或取消，远端可能已经接受；本地异常不能证明发送未发生。服务器接受也不能证明邮箱送达、用户读取或后续转发成功。因此组件不自动重试，也不把清理结果当作投递反馈。

## 为什么同一邮箱的两种写法都能发送

`Sender@bücher.example` 和 `Sender@xn--bcher-kva.example` 的本地部分都是 `Sender`。域名中的 `xn--bcher-kva` 是 `bücher` 的 ASCII 编码。旧版允许第一种地址，但第二种在连接 SMTP 前就报“请使用单一邮箱地址”。原因是 MimeKit 解析时已经把域名还原为 Unicode，接着代码拿解析结果和原始输入逐字符比较，两边的域名写法不同。

```diff
-string.Equals(parsed.Address, address.Address, StringComparison.Ordinal)
+string.Equals(parsed.Address, MailboxAddress.DecodeAddrspec(address.Address), StringComparison.Ordinal)
```

现在校验先把输入的域名也转为 MimeKit 使用的表示，再比较整个地址。本地部分仍按原字符比较，显示名仍要单独放在 `DisplayName`。同一个 `Mailbox` 方法处理发件人、收件人、抄送和密送，所以四处都能使用两种域名写法。

回归测试的服务器没有声明 SMTPUTF8。两种写法都产生 `MAIL FROM:<Sender@xn--bcher-kva.example>`；密送地址出现在 `RCPT TO`，邮件正文的 MIME 头里没有 Bcc。测试还覆盖了同一域名混用 ASCII 编码标签和 Unicode 标签的情况。这项验证使用 ASCII 本地部分；含非 ASCII 本地部分的地址仍受服务器能力限制。[地址校验](../Email/SmtpEmailSender.cs) · [回环 SMTP 用例](../../../test/MS.Microservice.Notifications.Tests/Email/SmtpEmailSenderTests.cs)

## 模板扫描与编码

扫描器按顺序查找双花括号，一次替换每个 token。名称采用点分 ASCII 标识符，各段为 `[A-Za-z_][A-Za-z0-9_]*`。缺失值抛出 `KeyNotFoundException`；非法、未闭合或游离闭合 token 抛出 `FormatException`。名称比较沿用调用方字典的比较器，null 值写为空字符串。

替换值不会再次进入扫描器，所以值中的 `{{other}}` 保留字面内容，不形成递归或代码执行。普通单花括号保留；双花括号属于模板语法，需要字面双花括号时可通过值传入。输出在内存中构建，宿主应限制模板和值的总大小。

HTML 模式使用 `WebUtility.HtmlEncode` 编码值，保留模板标签。该策略只适用于 HTML 文本节点；JavaScript、CSS、URL 上下文需要各自的编码与校验，模板本身仍由宿主管理。

## 依赖与验证

SMTP 使用 [MailKit 4.18.1](https://www.nuget.org/packages/MailKit/4.18.1) 及其传递依赖，许可证见 [MIT 声明](https://github.com/jstedfast/MailKit/blob/master/LICENSE)。模板实现只使用 .NET 标准库。Notifications 对 Core 的项目引用用于站内通知文件写入，SMTP 不使用 Core 执行传输。

本地回环 SMTP 测试验证真实协议、MIME、收件人、拒绝、取消及接受后清理失败。TLS 正向测试通过内部工厂把实际客户端锁定到临时证书的 SHA-256 指纹；另测公开构造器拒绝该自签名证书。测试不修改系统证书信任，也不向外部收件人发送消息。
