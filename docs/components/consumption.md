# 组件源码复制与本地包消费

可复用项目位于根 src 或各模块的 src；模块的 docs、src、test 与独立解决方案集中在同一目录。samples 中的业务模型、Host 和适配示例不属于共享组件依赖闭包。
使用 .NET SDK（版本由 global.json 固定）、Git 和 PowerShell 7 执行以下命令。

## 导出源码

在仓库根目录执行：

    ./build/export-modules.ps1 -Modules MS.Microservice.Messaging.SelfManaged.EFCore,MS.Microservice.Messaging.RabbitMQ -OutputDirectory ../message-components

输出目录必须不存在。脚本遍历 ProjectReference，复制选中组件及其依赖的受版本管理文件，
并带上 SDK、构建属性、中央包版本和公开 NuGet 源配置。它不会复制 samples、密钥、bin、obj。
module-manifest.json 记录源提交、文件 SHA-256 和项目闭包。

在导出目录独立构建：

    Set-Location ../message-components
    dotnet restore modules.slnx --configfile nuget.config
    dotnet build modules.slnx -c Release --no-restore

宿主随后引用导出目录中的项目。自行维护 DbContext、模型映射、迁移和 Secret。
不需要原仓库的解决方案、Lab 或隐藏的父目录配置。

## 打本地包

    ./build/pack-modules.ps1 -Modules MS.Microservice.Messaging.SelfManaged.EFCore,MS.Microservice.Messaging.RabbitMQ -OutputDirectory ../local-feed -Version 1.0.0-local.1

脚本按依赖顺序打包整个闭包，并生成 packages.sha256.json。每轮使用新版本，避免本地 NuGet 缓存
复用同版本旧包。消费项目在自己的 nuget.config 中配置此目录和 nuget.org，然后引用包。
运行时不需要源码目录。

## 推送项目配置到 GitHub Packages

**改包版本 → 合并或推送到 `master` → 在 Actions 看结果 → 在 Packages 查版本。** 工作流使用 GitHub 自动签发的 `GITHUB_TOKEN`。首批 `0.1.0` 已成功发布，涵盖 AI、AspNetCore、Caching、Logging 和三个共享依赖，共 18 个包。[首批发布记录](https://github.com/MarsonShine/MS.Microservice/actions/runs/47316985748)

### 1. 修改要发布的版本

以只发缓存基础包 `MS.Microservice.Caching` 的新版本为例，打开 [Caching 项目文件](../../MS.Microservice.Caching/src/MS.Microservice.Caching/MS.Microservice.Caching.csproj)，在现有的 `<PropertyGroup>` 中添加或更新这一行。`0.1.1` 是从首批 `0.1.0` 升级的示例，实际发包时请先在 Packages 查看当前版本，选一个更高且尚未发布的版本。

```xml
<PackageVersion>0.1.1</PackageVersion>
```

- **七个 AI 包统一升级**。在 [Directory.Build.props](../../Directory.Build.props) 修改 `AIChatVersionPrefix`。Abstractions、Core、QuestionGeneration、OpenAI、Azure、DeepSeek、Qwen 共用此版本。首个 MEAI 主版本定为 `1.0.0`。发布脚本会核对这七个包的版本，AgentHarness 和 Threading 不随它们改版。旧宿主还需按[迁移指南](../../MS.Microservice.AI/README.md#chat-api-migration)改源码并重新编译。
- **调整其他包的默认版本**时，修改 [GitHub.Packages.props](../../build/GitHub.Packages.props) 中的 `VersionPrefix`。项目中显式设置的 `VersionPrefix` 或 `PackageVersion` 优先。
- 包名、作者和说明可以在组件的 `.csproj` 中分别用 `PackageId`、`Authors`、`Description` 设置。若某个上层包必须依赖新版的内部组件，请同时提升上层包的版本，让它重新生成依赖版本。

### 2. 把改动合入 master

在功能分支提交版本改动和相关源码，创建 PR 并合并到 `master`。如果你已有权限直接推送，而且当前本地分支就是 `master`，可在仓库根目录执行下面的命令。示例只暂存版本文件，相关源码请在提交前一并暂存。

```powershell
git add -- MS.Microservice.Caching/src/MS.Microservice.Caching/MS.Microservice.Caching.csproj
git commit -m "chore: bump Caching package to 0.1.1"
git push origin master
```

触发条件是此次推送到 `master` 的变更命中工作流的 `paths`。最常用的触发文件是共享版本配置和发布范围内的 `.csproj`。改了源码要发新包时，把对应版本改动带进同一次推送。[完整触发路径](../../.github/workflows/github-packages.yml)

### 3. 确认新版本已经发布

1. 打开仓库 **Actions**，选 **Publish to GitHub Packages**，点开与本次提交对应的运行记录。[工作流运行列表](https://github.com/MarsonShine/MS.Microservice/actions/workflows/github-packages.yml)
2. 等 `pack` 和 `publish` 两项标记成功。`pack` 生成包含 `.nupkg` 和校验清单的 `github-nuget-packages` 产物。`publish` 按依赖顺序上传，跳过包源中已有的包名和版本。
3. 登录有权限的 GitHub 账号，打开仓库 **Packages**，点进 `MS.Microservice.Caching`，在版本列表确认预期版本。GitHub 新包默认私有。消费项目使用 `https://nuget.pkg.github.com/MarsonShine/index.json` 作为包源，并按 GitHub 文档配置读取凭据。[仓库 Packages](https://github.com/MarsonShine/MS.Microservice/packages) · [GitHub NuGet 包源文档](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)

### 本地预演与排错

如果想先确认打包结果，在仓库根目录用 PowerShell 7 运行下面的命令。每次预演使用一个尚不存在的输出目录，打开其中的 `packages.sha256.json` 可核对包名和版本。这一步只生成本地文件。

```powershell
./build/pack-release-modules.ps1 -GitHubPackages -OutputDirectory artifacts/github-packages-preview
```

| 遇到的情况 | 怎么处理 |
| --- | --- |
| Actions 里找不到本次运行 | 检查提交是否已到 `master`，推送的变更是否包含共享版本配置或相应的 `.csproj`。只改源码或文档通常不会触发发包。 |
| `pack` 失败 | 点开 **Pack configured projects**，从日志里的第一条错误开始查。修好源码或配置后，把包含触发路径变更的新提交推送到 `master`。 |
| `publish` 因临时网络错误失败 | 在这次运行页面选 **Re-run jobs → Re-run failed jobs**，复用同一提交的包产物。已经成功上传的版本会被跳过。 |
| `publish` 成功但版本列表仍是旧版本 | 对照上传日志和本次产物清单。如果预期包的 ID 和版本已存在，先提升它的版本，再推送一次。若整个包都看不到，请确认当前 GitHub 账号有访问权限。 |

关于重跑权限和操作入口，见 [GitHub Actions 重跑说明](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/re-run-workflows-and-jobs#re-running-failed-jobs)。

## 从 GitHub Release 发布到 NuGet.org

`Publish NuGet packages` 在 GitHub Release 发布时运行。它使用标签指向的提交，将 `nuget-v1.0.0` 转成 NuGet 版本 `1.0.0`。
[发布脚本](../../build/pack-release-modules.ps1)按[组件清单](../../build/module-tools.ps1)使用同一标签版本打包 AI、AspNetCore、Caching、Logging 的 15 个组件、Core.Reactive、EventBus，以及共享依赖 Core、Domain.Primitives、Threading，共 20 个包。标签覆盖项目中的版本，包括预发布后缀。为防止把 MEAI 契约发回旧版本，标签主版本至少应达到 `AIChatVersionPrefix` 的主版本。依赖 Core 的 Rx 扩展或旧进程内总线的调用方可分别查看[Rx 迁移说明](../../src/MS.Microservice.Core/README.md#rx-扩展迁移)和[事件总线迁移对照](../../src/MS.Microservice.Core/README.md#迁移旧进程内事件总线)。

首次发布前完成以下配置。

1. 在仓库 **Settings → Environments** 建立 `nuget` 环境，添加变量 `NUGET_USER`，值为 NuGet.org 账号名。
2. 在该 NuGet.org 账号的 **Trusted Publishing** 添加 GitHub 策略，填写仓库所有者 `MarsonShine`、仓库 `MS.Microservice`、工作流 `nuget-release.yml`、环境 `nuget`。为这些包 ID 授予发布权限，首次发布需要允许发布新包。
3. 工作流进入默认分支后，可以在 **Actions → Publish NuGet packages → Run workflow** 输入 `nuget-v1.0.0-rc.1` 预演。该入口只打包，在运行记录的 **Artifacts** 中提供 `nuget-packages` 和其中的 SHA-256 清单，无需 NuGet.org 凭据。

正式发包时，在 **New release** 选择包含该工作流的目标提交，创建 `nuget-v1.0.0` 标签，然后点击 **Publish release**。预发布可用 `nuget-v1.0.0-rc.1`，并勾选 **Set as a pre-release**。预发布后缀须小写，版本不带 `+` 构建元数据。只有已发布且使用 `nuget-v` 前缀的 Release 才会上传包。[New release](https://github.com/MarsonShine/MS.Microservice/releases/new)

工作流先保存 Actions 产物，再按依赖顺序上传到 NuGet.org。若部分包上传失败，在同一次 Actions 运行中重跑失败的任务，已上传的版本会跳过。包内容变化时使用新标签和新版本。

GitHub 和 NuGet 的配置细节见 [Release 触发事件](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#release)和 [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing#github-actions-setup)。

## 独立消费验证

    ./build/validate-module-consumption.ps1

默认验证全部共享组件。脚本在系统临时目录创建独立源码副本和包消费项目，完成构建、打包、
程序集类型加载。如果闭包包含 SelfManaged，还在两个独立业务 DbContext 中实际验证：

- 业务与消息同事务提交，失败事务不留下额外业务或出站消息。
- 持久化的中文、数值、消息 Id 和 UTC 时间保持一致。
- 重复投递只有一个持久化业务效果。

闭包包含对应组件时，消费项目还直接调用本轮包中的公共 API，验证以下行为：

- Threading：同键并发请求只执行一次回源，信号量租约释放后等待者取得名额。
- Caching：通过 DI 注册后并发回源只发生一次，相同资源在不同 scope 下保持隔离。
- Http.Resilience：本地 HTTP handler 模拟瞬时错误，GET 重试成功，POST 不重试；不访问外部服务。

- EventBus 的消费者从 DI 获取总线，使用基类变量发布派生事件，再退订并发布第二次。只有第一条消息进入处理器。
- 同时选入两个 MultiTenancy 适配器时，消费宿主执行租户授权，再用 SQLite 验证同键数据的归属。[多租户接入](../../MS.Microservice.MultiTenancy/README.md)

CI 使用以下入口及其依赖闭包。消费控制台通过 `PackageReference` 安装本轮包。NuGet source mapping 将闭包内的包 ID 限定到临时本地源，其他依赖从 nuget.org 还原，并保留默认漏洞检查。

    ./build/validate-module-consumption.ps1 -Modules @('MS.Microservice.Threading', 'MS.Microservice.Caching', 'MS.Microservice.Http.Resilience', 'MS.Microservice.Messaging.SelfManaged.EFCore', 'MS.Microservice.EventBus', 'MS.Microservice.MultiTenancy.AspNetCore', 'MS.Microservice.MultiTenancy.EFCore')

CI 另用以下命令验证 Rx 拆包。一个消费者只引用 Core.Reactive 并实际调用 `Partition`，另一个只引用 Core 并检查还原图中没有 `System.Reactive`。

    ./build/validate-module-consumption.ps1 -Modules MS.Microservice.Core.Reactive -ReportPath artifacts/validation/reactive-consumption.json

导出前会检查选定项目闭包内未跟踪的编译、资源和打包输入，发现遗漏时列出路径并失败。先审查并纳入版本管理再重试；脚本不会自动暂存或把未知源码带入导出。消费验证程序由脚本明确复制，不属于组件源码导出。

SelfManaged 消费验证使用 SQLite，不访问 Broker，也不替代 PostgreSQL/RabbitMQ 故障验收。消费宿主显式引用仓库 `Directory.Packages.props` 中既有版本的 `Microsoft.EntityFrameworkCore.Sqlite` 与 `SQLitePCLRaw.bundle_e_sqlite3`，实际版本记录在报告；它不导入中央版本文件，也不改变被测库包。此结果不代表其他 SQLite 原生组合已经验证。
报告默认保存在 artifacts/validation/module-consumption.json，记录 SDK、源提交、实际验证项和生成包的 SHA-256；临时源码、包和消费项目保留供检查。
使用 -Modules 可选择子集，使用 -ReportPath 指定报告位置。
[已执行的 Windows 验证记录](../validation/module-consumption.json)列出了源版本和范围。

公共 API 的基线比较与破坏性变更检测见 [API 兼容性校验](api-compatibility.md)。包消费验证检查实际调用行为，两项门禁分别执行。

## 接入边界

| 组件 | 宿主需要负责的内容 |
|---|---|
| Messaging.Abstractions | 注册稳定消息名称/版本，定义 Handler，使用最外层工作单元 |
| Messaging.SelfManaged.EFCore | 业务 DbContext、AddSelfManagedMessaging 模型、迁移、后台生命周期 |
| Messaging.RabbitMQ | Secret、Broker 拓扑显式初始化、连接和确认超时 |
| Messaging.Wolverine | 独立具体 DbContext、原生存储初始化、原生恢复配置 |
| Persistence.EFCore / SqlSugar | 数据库 Provider、业务映射、事务入口、数据库结构 |
| AspNetCore / Logging / Observability | 身份 Authority/Audience、权限、日志后端、遥测导出器 |
| Http.Resilience | 为选定的命名或类型化客户端设置目标地址、总超时与调用容量；明确哪些业务请求允许重试 |
| Idempotency.EFCore | 在业务 DbContext 注册模型并应用迁移；由同一工作单元提交业务和响应记录，安排过期清理 |
| AI.* | Provider 凭据、模型能力、超时、配额与成本报告 |
| Audio / Excel / EventSourcing | 平台限制、输入文件、资源所有权；事件溯源存储示例在 Lab |
| Media / Media.Inference | FFmpeg、原生库、字体及可选本地模型；输入权限、并发预算与结果发布 |
| Documents | PDF 输入密码与输出保护、文件大小和并发；目标平台 PDFium／Skia 运行时 |
| Notifications | SMTP 地址和凭据、发送任务与投递反馈；站内通知的私有目录、所属用户授权与历史保留期 |
| Tasks / Tasks.EFCore / Tasks.Coravel | 注册宿主 scoped DbContext、AddTaskCenter 模型和迁移；明确 Scope、稳定 JobId 和处理器版本；独立提交与现有事务内 Stage 分开使用，复用宿主 Coravel Scheduler；首版限单执行实例 |
| Tasks.Dashboard | 已有 IJobStore、认证、可信 Scope 回调和操作权限；用观察入口记录 Coravel 注册计划，页面资源内嵌；不注册数据库或调度器 |
| Search | 可信本地索引目录、从身份构造 Scope、稳定文档标识与递增版本；宿主提取正文并显式发布，初次大导入后按需 Optimize；首版单写者，索引明文保存 |

教育图像场景的源码复制需包含 samples/AI 中的场景类库及其共享依赖；
它不是 AI.Core 的默认功能。QuestionGeneration Harness 可以单独引用。
