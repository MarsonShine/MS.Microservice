# Laboratory host

This host contains local-identity, file, functional and event-sourcing examples. It does not run inside the production reference host. The default launch profile uses the Lab environment and port 5210.

首次直接启动 Lab 前，在仓库根目录初始化任务、审计与敏感数据三个 SQLite 示例库。使用 `build/start-local.ps1 -Lab` 时脚本已在发布目录执行这一步。

```powershell
$labRoot = (Resolve-Path samples/Lab/MS.Microservice.Lab).Path
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -c Release -- --context tool-demos --lab-root $labRoot
```

`--lab-root` 指向 Web 宿主实际内容根目录。迁移工具不加载 Web 项目的 appsettings。自定义存储路径时，为两个进程提供一致的 `ToolDemos__AuditStorageDirectory`、`ToolDemos__TaskCenterDirectory` 环境变量，或把对应的配置参数传入迁移命令。自定义 Web 根时同时传入 `--webroot`。迁移可重复执行，只初始化空库，不升级或清空已有表。原有 `--context all` 仍只迁移 Activation 和 EventStore。

Lab 笔记可以按共享表租户隔离。启用前先运行 `tenant-notes` 迁移，然后配置可信发行方、租户成员和 SQLite 路径。端点默认关闭。[配置与第一条笔记](../../../MS.Microservice.MultiTenancy/README.md)

Azure Chat、Speech 和文生图的真实调用使用独立的 [Azure Lab](../MS.Microservice.Lab.Azure/README.md) 控制台项目。

### Lab 认证和管理权限

通过 `LabTokenIssuer__SigningKey` 注入至少 32 个 ASCII 字符的随机密钥。签发和验证只使用 `LabTokenIssuer` 的 Issuer、Audience 与本地密钥。轮换时把仍有效的本地旧密钥放入 `LabTokenIssuer__PreviousSigningKeys__0` 等配置项，旧令牌过期后移除。原 `IdentityOptions:JwtBearerOption` 中的额外签发者、受众和密钥不再扩大信任范围。外部身份使用 Reference 的独立认证方案。

登录、健康探针和显式公开的任务面板外壳可匿名访问。已启用的 Swagger 和静态文件保留原访问方式。其余未标注的端点默认要求登录。每次验证令牌都会按本地 ID 检查账号，已停用、已删除、主体不一致或不存在的账号返回 401。数据库不可用时请求失败，不降级放行。未知地址继续返回 404。

升级 Web 前先执行下方 Activation 迁移，为现有账号添加初始值为 0 的 `TokenVersion` 列。切换时停用仍接受旧令牌的实例。旧令牌没有 `token_version`，用户须重新登录。修改或重置密码、停用账号以及调用 `POST /api/v1/account/logout-all`（成功返回 204）都会使该账号的所有旧令牌失效。升级同一密码的哈希不影响会话。

本地 JWT 的 `id` 和 `sub` 必须指向同一账号。Bearer 验证通过后，工具、任务和审计通过 `NameIdentifier` 读取该 ID，租户中间件还会核对原始签发者和成员资格。令牌自带的 `NameIdentifier` 如果重复或与主体冲突，认证失败。

| 操作 | 权限码 |
| --- | --- |
| 读取自己的有效权限 | `account.permissions.read` |
| 查看用户或角色列表 | 分别为 `users.read` 和 `roles.read` |
| 建号 | `users.create` |
| 修改用户，两种写法共用 | `users.update` |
| 建号时分配角色，或修改时新增、替换、清空角色 | 额外要求 `users.roles.assign` |
| 重置其他用户密码 | 额外要求 `users.password.reset` |
| 创建事件溯源订单 | `orders.create` |
| 查看、修改他人或旧版无归属的订单 | `orders.manage` |
| 消息审计与运维 | `lab/messaging/operations` |

订单创建事件和快照记录创建者的本地账号 ID。创建者可以查看和修改自己的订单。客户编号、请求中的归属字段和旧版事件中的昵称都不授予访问权。其他账号访问时，除非有跨账号管理权限，否则返回 404。两个订单权限独立授予，默认示例账号不会自动获得。

`modify` 和 `modify-functional` 使用同一套校验、授权和保存逻辑。修改时须提交完整的 `roles` 列表。省略、传入 `null` 或包含空元素均返回 400。只改资料时应传回原角色，显式提交 `[]` 会移除全部角色。不能从 Web 修改自己的角色。拥有分配角色或重置密码权限的角色受保护，不能通过 Web 授予或移除，也不能修改持有者的资料或重置其密码。持有者可修改自己的资料和密码，须保留原角色。管理员授权由受控的数据库管理流程处理。普通账号和消息运维账号不会自动获得用户管理权。

建号和修改用户的请求保留原字段名 `passowrd`，值使用 UTF-8 文本的 Base64 编码。无效编码返回 400。建号必须提供密码，修改时留空表示保留原密码。Base64 可以还原，传输时须使用 HTTPS。

授权和 `GET /api/v1/account/auth` 只采纳令牌与数据库共有的角色。移除角色在下次授权时生效。新增的角色 ID 需要重新登录才能写入令牌。如果撤销后又恢复了同一个角色 ID，尚未失效的旧令牌也能重新使用该角色。需要终止全部会话时应同时撤销令牌。已有角色上的权限变化在下次查询生效。清单返回权限码，客户端仅用它控制界面显示。

`/api/v1/demo/aggregation/register` 和 `/api/v1/demo/composition/change-password` 是独立的 SQL 教学示例。前者要求 `users.create`，后者可指定账号，要求同时持有 `users.update` 和 `users.password.reset`。示例使用 `ActivationReaderConnection` 搜索路径下的 `users` 教学表，与 Activation 账号分开。仅在隔离环境使用虚构数据，避免给真实只读账号开放写权限。示例密码改用 ASP.NET Core Identity 哈希。旧示例写入的明文不能用于验证，重新准备测试账号并清理旧值。

#### 角色级权限缓存

假设系统有 10 万名用户、100 个角色、1,000 项权限，每名用户平均拥有 3 个角色。按用户缓存，最多要保存 **10 万份权限集合**。按角色缓存，同一角色的用户共享一份权限集合，每个实例在同一授权版本下最多只需 **100 份**。

每次请求仍会核对用户当前拥有的角色和 JWT 中的角色，只使用两者共有的角色。撤权在下次认证时生效。修改角色权限会更新共享版本，所有角色的权限按需重新加载，无需逐个清理用户缓存。

Lab 默认开启角色缓存。升级前先执行下方 Activation 迁移。暂不迁移时，设置 `LabAuthorization__CacheRolePermissions=false` 并重启 Web，继续实时查库。

[性能数据与迁移注意事项](../../../docs/validation/T-20261230-LAB-ROLE-CACHE/summary.md)

#### 升级已有的 Activation 库

切换到新版本前先备份权限表并暂停权限写入。在环境变量中指定 `ConnectionStrings__ActivationConnection`，从仓库根目录显式执行下面的命令。

```powershell
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -- --context activation --normalize-lab-permissions
```

旧的 `Account/Auth`、`User/List`、`User/CreateUser` 和 `User/RoleList` 按上表转成权限码。`User/Modify` 与 `User/ModifyFunctional` 共用 `users.update`。清理首尾空白和斜杠后按大小写无关的方式识别已登记的值。旧路径、大小写不符或带多余空白的权限值在迁移前不会授权，也不会出现在权限清单中。未知路径保留在数据库中，但不会被当成 Lab 权限。迁移保留动作 ID 和角色关联。不同原值对应同一权限码时，命令报告动作 ID 并中止本批权限更新。先核对这些动作的角色授权，再由管理员决定如何统一，随后重跑。再次执行应报告 0 项修改。回退旧版本前恢复原路径和对应的角色授权。

迁移不会给已有角色追加新权限。请在切换前核对管理员的 `roles.read`、`users.roles.assign`、`users.password.reset` 等授权。独立演练库可设置 `LabBootstrap__AdminPassword`，使用至少 16 个字符的独立随机口令，再执行下列命令。该命令只接受以 `ms_lab_` 开头的数据库。

```powershell
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -- --context activation --seed-lab-admin
```

`lab-admin` 仅获得用户管理相关权限。重复初始化不会重置口令或恢复已撤销的权限。同名用户与保留角色不匹配时，命令拒绝自动接管。原有 `--seed-lab-users` 仍只创建消息运维和普通读者账号。

[本轮六阶段验收](../../../docs/validation/T-20261229-LAB-ACCESS/summary.md)列出会话撤销、订单归属、角色保护、升级步骤和写入性能。[上一轮验收](../../../docs/validation/T-20261229-LAB-RBAC/summary.md)保留了最初的查询计划和三档读取负载结果。

The local account/password login is for this laboratory. Password request Base64 is an encoding, not encryption; company services use the separate reference host's external JWT/OIDC integration. Existing Activation/EventStore practice databases remain separate from reference databases.

`ApiEncryptOptions:IsEnabled` defaults to `false`. When enabled, `/api/lab/encryption/echo` accepts a new RSA-OAEP + AES-GCM envelope for its registered DTO; `/api/lab/encryption/plain` keeps plain JSON through `[NoEncrypt]`. Supply the RSA private key as `ApiEncryptOptions__PrivateKey` from the deployment environment. The binder belongs to the optional AspNetCore.Encryption component; see [加密请求模型绑定](../../../MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore.Encryption/docs/encrypted-model-binding.md).

可靠消息实验通过 LabMessaging:Enabled=true 显式启用，使用
ConnectionStrings:LabMessagingDatabase 和 Messaging 配置；默认 SelfManaged，也可选择 Wolverine。
使用 Reference.DatabaseMigrator 显式初始化此独立数据库（将 ReferenceDatabase 环境变量指向实验库）。
登录 Lab 后可调用 `POST /lab/messaging/profiles`。读取 `GET /lab/messaging/audit`、查询消息状态和失败记录、重放消息都要求 `LabMessagingOperations` 策略（权限码 `lab/messaging/operations`）。业务服务和处理器直接复用 Reference 类库，两个 Host 互不引用。

旧 Activation 数据库、Inbox/Outbox 表及迁移历史保留。旧练习保存不再自动产生消息，
旧待发送和死信数据不会自动迁移或派发；需要处置时先备份并人工核对。
新的消息实验与旧练习数据库必须分离。领域事件的跨边界映射见 Reference.Application。

旧实现已从可编译项目移除。早期状态机源码可在提交 2d2273c 查看；它不是当前接入示例。
当前组件回归分别位于 Messaging.SelfManaged.EFCore.Tests、Messaging.RabbitMQ.Tests、
Messaging.Wolverine.Tests。Messaging.IntegrationTests 对两种实现运行相同业务断言；
显式开启 RUN_MESSAGING_INTEGRATION_TESTS=true 时，缺少依赖会失败，不能以跳过代替验收。

## 工具组件 API 演示

工具接口位于 `/api/lab/tools`，只在 Lab 宿主提供。启动后打开 `http://localhost:5210/swagger`，按现有 Lab 登录流程获取 JWT，在 Swagger 的 Authorize 中填写令牌，再使用 Try it out 上传文件或提交 JSON。

接口演示组件的正常使用：图片、音频、视频和文档处理直接下载结果，识别和查询返回 JSON。参数含义、默认值、枚举数值、输出类型及运行前提均写在 Swagger 中。这里不提供故障注入或边界用例接口。

| 路由分组 | 可体验的核心功能 |
| --- | --- |
| `/images` | 裁剪、旋转翻转、缩放、转格式、纯色背景、文字／Logo 水印 |
| `/codes` | 生成二维码和条码 PNG，上传图片识别内容与定位点 |
| `/videos` | 信息读取、编辑转码、有序拼接、截帧、提取音轨、带时间范围的文字／Logo 水印 |
| `/inference` | OCR、带线框表格、自动图片去水印、蒙版修复、抠图、两倍增强、自动／手动视频修复 |
| `/audio` | 信息读取、剪辑、音量与淡变、合并、混音、转码和单声道转立体声 |
| `/spreadsheets` | Excel／CSV 商品导入导出、带定位错误的校验报告、错误下载与校验后汇总，CSV 原始记录读写 |
| `/documents` | PDF 信息、文字、选页重排、合并拆分、PNG 渲染、水印叠加；Word 模板下载与填充 |
| `/rendering` | HTML／CSS 排版为 PDF，可信普通 DOCX 转 PDF |
| `/files` | 私有文件保存、下载、元数据、删除、SHA-256、重复候选、ZIP 打包解包 |
| `/text` | 精确逐行比较、指定编码转换、JSON 格式化与压缩 |
| `/notifications` | 模板预览、SMTP 邮件、阿里云模板短信、本人站内通知发布／查询／已读 |
| `/s3` | 本人命名空间下条件写入、查询、下载、删除和临时 GET 地址 |
| `/tasks` | Coravel 持久任务：提交文档索引、查看进度／历史、取消与重试 |
| `/search` | 文件名／逻辑路径搜索、正文检索、可选精确总数 |
| `/audits` | 自动采集订单／库存／审批变化，按操作标识查看同事务审计明细 |
| `/cache` | 重复读取观察源读取次数，修改后失效、主动清除和用户隔离 |
| `/sensitive-data` | JSON／日志预览、受保护 CSV、同事务审计中的掩码和变更事实 |
| `/image-batches` | 复用下文已有后台队列，查看批量处理进度、取消、重试与下载 |

可以按以下顺序查看实际效果：

- **Excel／CSV**：先调用 `/spreadsheets/excel/export` 或 `csv/export`，再上传到对应的 `import-report` 查看报告、`import` 执行校验后商品汇总，错误通过 `import-errors` 下载；[DataTransfer 流程](../../../docs/components/data-transfer.md)包含类库和 HTTP 示例。CSV 原始记录仍可用 `csv/write` 与 `csv/read` 读写。
- **Word → PDF**：下载 `/documents/word/template-sample`，到 `word/fill` 上传模板并填入 Tag 字典，最后把结果上传到 `/rendering/docx-pdf`。
- **文件与 ZIP**：上传后保留返回的 key、originalFileName 和下载地址，再查询摘要、比较重复候选或删除；ZIP 解包返回的每个文件也有独立下载地址。[Files 常用流程](../../../docs/components/files.md)包含类库和 HTTP 接入步骤。
- **媒体**：先编辑或加水印，再使用 `/inference/watermarks/remove` 下载结果、蒙版和报告，检查误选后用 `repair` 上传修正蒙版。视频修复下载 FFV1 MKV 预览包，需要 MP4 时再调用视频转码。
- **通知**：先渲染模板或发布一条本人站内通知；配置邮件／短信服务后再主动调用发送接口，发送会产生真实邮件或短信。

例如上传图片并下载 WebP：

```powershell
curl.exe -X POST http://localhost:5210/api/lab/tools/images/process `
  -H "Authorization: Bearer $token" `
  -F "File=@photo.png;type=image/png" `
  -F "Width=800" -F "Height=600" -F "Format=2" `
  -o resized.webp
```

### 运行前提与配置

`appsettings.Lab.json` 的 `ToolDemos` 提供配置位置；凭据通过环境变量或用户机密提供，例如 `ToolDemos__Smtp__Password`。模型和 Python 路径须为绝对路径，模型文件及依赖须提前部署；接口不会下载模型或安装环境。改变已加载模型的配置后应重启宿主。

| 功能 | 必要配置／环境 |
| --- | --- |
| 图片文字水印、视频文字水印 | 无需填写字体路径；Windows优先微软雅黑，其次黑体／宋体，否则使用平台默认字体。`FontFilePath` 可覆盖默认字体，字体须包含目标字形 |
| 视频基础处理 | `FfmpegExecutablePath`／`FfprobeExecutablePath`，默认使用 PATH 中的 `ffmpeg`／`ffprobe` |
| OCR、表格 | `PythonExecutablePath`、`OcrModelDirectory`；[OCR 依赖与模型清单](../../../MS.Microservice.Media/src/MS.Microservice.Media.Inference/README.md#图片文字识别) |
| 图片自动去水印 | Python、`MiganModelPath`、`WatermarkDetectorModelPath` 及检测依赖；手动图片修复只需 MI-GAN |
| 视频去水印／修复 | Python、FFmpeg、MI-GAN 和视频依赖；自动模式另需水印检测模型 |
| 抠图、两倍增强 | `BackgroundRemovalModelPath`／`SuperResolutionModelPath`；使用 .NET 推理，无需 Python |
| HTML → PDF | Windows，已安装 Edge／Chrome；`HtmlBrowserChannel` 默认 `MicrosoftEdge`，也可指定 `HtmlExecutablePath` |
| DOCX → PDF | Windows，安装完整 LibreOffice 后自动查找 PATH、Program Files；非标准位置填写 `LibreOfficeExecutablePath`，指向 `program/soffice.com` |
| SMTP、短信、S3 | 分别配置 `Smtp`、`Sms`、`S3` 子节并显式设置 `Enabled=true`；密钥不作为 API 参数传入 |

上述具备默认值或可自动查找的配置，留空即可使用默认行为。显式填写的无效路径仍会报错；系统字体缺少所需字形时，请安装相应字体或设置 `FontFilePath`。

缺少配置的功能返回 `503` 和对应配置键，其他工具仍可使用。PDF PNG 渲染依赖部署包内的 PDFium 原生库；部分音频编解码依赖 Windows 或原生 LAME。完整组件限制见 [Audio](../../../src/MS.Microservice.Audio/README.md)、[Documents／Rendering](../../../MS.Microservice.Documents/src/MS.Microservice.Documents.Rendering/README.md) 和 [Inference](../../../MS.Microservice.Media/src/MS.Microservice.Media.Inference/README.md)。

同步演示统一限制每份上传 20 MiB、请求合计 25 MiB、下载结果 64 MiB；具体画布、页数等以各字段说明为准。媒体推理全局串行，原生模型按需加载并复用；抠图实测单任务峰值约 6.4 GiB，宿主仍须留足余量。自动识别、去水印、抠图和增强均需人工查看效果，不能据此证明原始细节或保证识别正确。

私有文件与站内通知按当前用户隔离，其他用户的 key 不可访问；文件默认保存在内容根目录的 `.tools/tool-demo-files`，可通过 DELETE 清理。临时处理结果在读取完成后清理，清理失败记录到宿主日志；持久文件的容量与保留期由宿主管理。SMTP／短信成功只表示服务商接受，S3 写入异常不代表远端未提交，应使用已知 key 核对，避免盲目重试。

接口组织、资源所有权与 Swagger 验证见 [工具 API 接入设计](docs/tool-demo-design.md)。

## 任务中心可视化面板

启动 Lab 后打开 `http://localhost:5210/task-center/`。使用 Cookie 登录的宿主会沿用当前身份；Lab 使用 JWT，可点击“连接”，填写现有登录返回的 Bearer 令牌。令牌只保留在页面内存中，不写入本地存储。

面板展示本人最近任务的状态、进度、时间和执行次数。点击任务名称查看执行历史、失败代码及结果引用；可取消排队／运行中的任务，也可在剩余次数内重试失败、中断或取消的任务。页面默认每 5 秒刷新，支持状态筛选、当前列表文字筛选和按完整任务 ID 查询。

“定时计划”页展示观察入口注册的 Coravel 配置；Lab 当前显示“持久任务派发”。该目录只读，不表示当前正在运行的计划，也不推算下一次执行时间。任务及历史继续复用已有持久任务中心，没有新增调度器或应用服务。其他宿主的引用、权限和挂载方法见 [Dashboard 组件](../../../MS.Microservice.Tasks/src/MS.Microservice.Tasks.Dashboard/README.md)。

## 文档后台索引与检索

这些接口要求登录身份，复用 `/files` 的私有文件存储，不需要启动新服务。按下列流程体验：

1. 在 Swagger 调用 `POST /api/lab/tools/files` 上传 `report.txt`，复制返回的 `key`。
2. 调用 `POST /api/lab/tools/tasks/documents/index`，例如：

   ```json
   { "fileKey": "上传返回的 key", "documentId": "report", "version": 1,
     "fileName": "report.txt", "logicalPath": "/finance/report.txt", "useOcr": false }
   ```

3. 用返回的 `jobId` 查询 `GET /api/lab/tools/tasks/{jobId}`；状态为 `Succeeded` 后，查询 `/api/lab/tools/search?query=report`，或正文查询 `?query=revenue&target=Content&snippetLength=200`。JSON 状态枚举默认使用数字：0 等待、1 运行、2 成功、3 失败、4 取消、5 中断。

| 参数／操作 | 使用说明 |
| --- | --- |
| `countMode=Fast` | 默认返回前 50 条，`totalHits=null`，`hasMore` 准确；`countMode=Exact` 额外计算精确总数 |
| `target` / `match` | `FileName`、`Path` 默认 `Contains`，可选 `Prefix`；`Content` 默认 `AllTerms`，可选 `Phrase` |
| `sort` / `cursor` | 默认 `Path`；正文可选 `Relevance`。用 `nextCursor` 翻页，索引更新导致 409 时从第一页重查 |
| `extension` / `directoryPrefix` | 按扩展名或逻辑目录筛选；逻辑路径不用于读取服务器文件 |
| 更新／删除 | 同一 `documentId` 以更高 `version` 提交新文件；`DELETE /search/{documentId}?version=2` 删除索引，不删除原文件 |
| 取消／重试 | `/tasks/{jobId}/cancel` 协作取消，`retry` 使用原参数重排队；最多执行 3 次，不撤销已写入索引的变更 |

支持 UTF-8 TXT／MD／JSON／CSV、DOCX、PDF；PNG／JPEG／WebP 必须设置 `useOcr=true`。PDF 先提取文字层，仅在启用 OCR 时识别无文字页面。OCR 仍需上述 Python、依赖和本地模型，普通文本、DOCX、带文字层 PDF 无需 Python。单文件 20 MiB、PDF 50 页、正文 200 万字符；不支持密码文件或旧版 `.doc`，提取不到正文时任务失败，详细异常查看宿主日志。

任务 SQLite 默认位于 `.tools/task-center/tasks.db`，检索索引位于 `.tools/document-search`；可通过 `ToolDemos:TaskCenterDirectory`、`ToolDemos:SearchIndexDirectory` 配置 webroot 之外的目录。两者跨重启保留，首版只运行一个宿主实例；Lab 以读写模式打开已初始化的演示库，生产接入由宿主管理迁移。后台索引任务声明为可安全重试，重启保留执行历史并恢复未完成任务；版本规则阻止较旧任务覆盖更新或删除。

商品 CSV 也可以交给任务中心处理。先用 `Lab.DatabaseMigrator --context data-transfer` 初始化独立的 SQLite 库，再上传 CSV 并提交导入。成功后能下载错误报告，也能把这次导入的商品导出来。 [启动命令、接口与示例文件](../../../MS.Microservice.Tasks/docs/data-transfer-jobs-design.md)

要演练索引丢失后的恢复，先初始化 `search` 登记库并打开 `ToolDemos:SearchCatalogEnabled`。文件撤回会写进登记，离线重建按登记恢复文档和删除记录。 [索引重建实验](../../../src/MS.Microservice.Search/docs/index-synchronization-design.md)

初次大批导入可在 SDK 中显式 `Optimize` 排序段，日常增量只发布；相关度排序、游标页和未排序新段仍需收集匹配结果，快速模式不保证所有场景耗时相同。查询只读已发布索引。使用方式及性能测量见 [Search](../../../src/MS.Microservice.Search/README.md)，任务复用见 [Coravel 接入](../../../MS.Microservice.Tasks/src/MS.Microservice.Tasks.Coravel/README.md)。

## 敏感字段示例

使用虚构数据调用 `POST /api/lab/tools/sensitive-data/preview`，查看 JSON、导出字段投影，日志可在宿主现有日志后端查看；`export` 下载受保护 CSV。Phone／Email 掩码，InternalNote 从这些输出中排除。

调用 `POST /sensitive-data/records` 创建本人记录，再用 `PUT /sensitive-data/records/{id}` 修改手机号或内部备注，最后用返回的 operationId 查询 `GET /sensitive-data/operations/{operationId}`（均在 `/api/lab/tools` 前缀下）。`Masked` 表示只保留展示掩码；`ChangedOnly` 只有字段变更事实，没有前后值。手机号从 `13800138000` 改为 `13899118000` 时掩码相同，审计仍记录真实变化。

示例库位于 `.tools/sensitive-data/records.db`，与已有审计演示库分离。**业务原值仍保存在该私有库中，输出保护不是数据库加密**；请只使用虚构数据。其他用户查询记录或操作返回 404。声明方式、适用输出入口与 AOT 限制见 [Core](../../../src/MS.Microservice.Core/README.md#敏感字段)；完整注册、扫描、执行流程和 Lab 代码入口见 [敏感字段的注册、扫描与执行链](../../../src/MS.Microservice.Core/docs/sensitive-data-design.md)。

## 缓存治理示例

缓存示例使用 `GET /api/lab/tools/cache` 连续读取两次，观察 `sourceReads` 保持不变；`PUT` 提交 `{ "value": "已更新" }` 后再 GET，确认新值及一次源读取。`DELETE` 仅清除缓存，源数据保留。键按当前用户隔离，计数是本进程所有用户的累计数。

| 配置 | 默认值 | 作用 |
| --- | --- | --- |
| `Caching:Enabled` | `true` | `false` 时直接读源，不要求 Redis 配置 |
| `Caching:Backend` | `Memory` | `Memory` 只使用进程内缓存；`Redis` 添加 Redis 共享层 |
| `ConnectionStrings:CacheRedis` | 未配置 | Redis 模式必填，使用 StackExchange.Redis 连接串 |
| `Caching:Redis:InstanceName` | `MS.Microservice.Lab:` | Redis 键前缀；不同部署应使用不同前缀 |
| `Caching:LocalExpirationSeconds` / `ExpirationSeconds` | `30` / `300` | 本地／共享绝对 TTL（秒）；本地 TTL 不得大于共享 TTL |

例如用环境变量启用 Redis，然后按现有方式启动 Lab：

```powershell
$env:Caching__Backend = "Redis"
$env:ConnectionStrings__CacheRedis = "localhost:6379,ssl=false"
$env:Caching__Redis__InstanceName = "lab-demo:"
```

连接串中的凭据通过环境变量或用户机密提供。`prefix` 应写在 `InstanceName`，不要放进连接串；StackExchange.Redis 使用共享长连接，不接受其他客户端的 `poolsize` 参数。启用时未知后端、缺失连接或无效配置会在注册时失败；Redis 故障期间的读写行为见 [Redis 组件](../../../MS.Microservice.Caching/src/MS.Microservice.Caching.Redis/README.md)。连接由 Redis 缓存提供程序管理，业务 Redis 连接保持独立。

Redis 模式下，本地条目过期后可从共享层取值，此时 `sourceReads` 仍保持不变。API 返回的 `sharedTtlSeconds` 是策略值，只有 Redis 模式实际存在共享层。**示例源仍在本进程内存中，重启会重置；Redis 中未过期的旧缓存可以继续返回。** 它用于体验缓存行为，不能作为跨实例共享业务数据示例。测试时先 DELETE 清除本人键；生产中应使用共享数据库，并在提交成功后失效，其他实例的本地缓存仍可能保留至本地 TTL 到期。

注册、指标及其他使用方式见 [缓存组件](../../../MS.Microservice.Caching/src/MS.Microservice.Caching/README.md)。Lab RBAC 每次认证都检查数据库中的账号状态。角色权限使用[独立的本机缓存](#角色级权限缓存)，撤权不等待缓存过期。

## 自动业务审计示例

在 Swagger 登录后按以下流程体验，不需要配置 PostgreSQL：

1. `POST /api/lab/tools/audits/orders` 提交 `{ "quantity": 2 }`，创建本人订单和两条库存，各有 100 件。保留返回的 `order.id` 和 `operationId`。
2. `POST /api/lab/tools/audits/orders/{id}/approve` 审批，状态变为 Approved，两条库存各减至 98。返回新的 `operationId`。
3. `GET /api/lab/tools/audits/operations/{operationId}` 查看审批产生的四条明细：订单、两条库存、审批记录。它们来自三张业务表，共享一个操作标识和保存序号。
4. `GET /api/lab/tools/audits/orders/{id}` 核对当前状态。读取不产生业务审计。

入口上的 `[AuditOperation]` 自动建立身份，EF 模型声明选择字段，业务 action 只修改实体并保存。变化 JSON 的 `beforeKnown=false` 表示不知道原值，不能解释为原值为 null。审批业务和审计在同一事务中保存；已审批或并发冲突返回 409。其他用户的订单、操作明细均返回 404。

演示 SQLite 保存在 `.tools/audit-demo/auditing.db`，跨重启保留；`ToolDemos:AuditStorageDirectory` 可改为 webroot 外的私有目录。启动前运行 `tool-demos`，Web 启动时不建表。生产组件的迁移、字段选择与使用限制见 [EFCore 接入](../../../MS.Microservice.Persistence/src/MS.Microservice.Persistence.EFCore/README.md#automatic-business-auditing)，采集流程见 [技术设计](../../../MS.Microservice.Persistence/docs/automatic-auditing.md)。

## 图片后台批处理

配置 `ImageBatches:Enabled=true` 后，已登录的 Lab 用户可上传一批图片，异步缩放并转换为 PNG／JPEG／WebP。使用现有上传校验、Media 和 Core 本地存储；无需启动另一个服务。

```powershell
curl.exe -X POST http://localhost:5210/api/lab/tools/image-batches `
  -H "Authorization: Bearer $token" `
  -F "Files=@first.png" -F "Files=@second.jpg" `
  -F "Width=1280" -F "Height=720" -F "Format=Webp" -F "Quality=85"
```

创建成功返回 `202`、任务 Id 和状态地址。宽高须同时提供，也可同时省略；默认 `Contain` 等比例适配，另可选 `Cover`／`Stretch`。进度按已完成文件数计算，只有整个批次成功才可下载结果。

JSON 的 `state` 使用枚举数值：`0` 准备、`1` 排队、`2` 处理中、`3` 成功、`4` 失败、`5` 已取消。

| 路径（前缀 `/api/lab/tools/image-batches`） | 用途 |
| --- | --- |
| `POST /` | 上传并创建任务 |
| `GET /{id}` | 查询状态、完成数及输出信息 |
| `POST /{id}/cancel` | 请求取消；运行中的当前步骤可能需要等待 |
| `POST /{id}/retry` | 从保留输入创建新任务，只允许失败或取消的原任务 |
| `GET /{id}/files/{index}` | 下载成功批次的第 index 个文件，从零开始 |
| `DELETE /{id}` | 删除已结束任务及其全部本地文件 |

所有操作按已验证身份的 NameIdentifier 检查所属用户，其他用户和不存在的任务均返回 `404`。进行中任务或正在复制以供重试的任务不能删除。容量已满返回 `429`，先删除已结束记录再提交。

| `ImageBatches` 配置 | 默认值 | 说明 |
| --- | --- | --- |
| `Enabled` | `false` | 显式启用实验入口 |
| `StorageDirectory` | `.tools/image-batches` | 内容根目录下的可信私有相对目录，不由静态文件中间件公开 |
| `MaximumJobs` / `MaximumFiles` | 16 / 8 | 全局保留记录数（含准备和已结束任务）／每批文件数 |
| `MaximumFileBytes` / `MaximumBatchBytes` | 5 MiB / 20 MiB | 按实际读取字节检查，不仅依赖上传声明长度 |
| `MaximumOutputBytes` | 32 MiB | 每份编码结果上限 |

multipart 请求总上限沿用 25 MiB。图片单边最多 4096、最多 4M 像素，输入和变换后画布均受限；格式签名通过后仍可能因完整解码失败而进入失败状态。质量参数范围 0–100，PNG 的该参数不控制文件大小。

这是单进程、单工作线程的实验队列，**任务元数据重启后丢失**，没有自动重试或跨实例协调。失败或取消的部分结果不可下载，但仍占磁盘，删除任务才会清理；重启遗留目录由宿主管理。需要持久化调度时，应接入已有数据库和 Messaging 组件。流程和状态约束见 [批处理设计](docs/image-batches-design.md)。

演练账号由 Lab.DatabaseMigrator 的 --seed-lab-users 显式创建，并且仅允许 ms_lab_ 前缀数据库。
必须配置 LabBootstrap:OperatorPassword 和 ReaderPassword（至少 16 字符）。
lab-operator 获得消息运维动作，lab-reader 没有此动作；密码使用 PasswordHasher 存储。
重复执行不会覆盖已有账号的密码或权限。正式 Reference Host 没有此初始化入口。
