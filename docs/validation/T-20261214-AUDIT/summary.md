# 2026-12-14 仓库排查与回归记录

**全解 Release 复验通过**。52 个测试程序集共 3,928 项通过、0 项失败、160 项跳过。逐项核对 TRX，首轮 15 项失败均已通过。测试总数较首轮增加 3 项，来自 ZIP 回归测试。

首轮按 Git 跟踪清单扫描 1,262 个 C# 文件，重点追踪取消、同步等待、保存结果、冗余查询和未引用代码。核对了 214 条可静态解析的项目引用，未发现目标缺失。主解决方案收录 149 个项目中的 123 个。其余基准、探针与消费样例未单独构建。未逐行人工审读全部文件，未做外部服务集成、性能实测或旧二进制消费验证。

## HTML 转 PDF 与 SMTP TLS 最终复验

**PASS，13/13**。用前次失败的测试全名和参数核对本次 TRX，10 个 HTML 渲染用例及 3 个 SMTP TLS 用例全部通过。两个项目在默认 VSTest 宿主、系统临时目录和独立的 C 盘构建输出目录下执行。Rendering 99 通过、6 个 Word 用例跳过，Notifications 90 通过，无失败。本次没有修改产品、测试代码、系统策略、证书校验、浏览器沙箱或超时。

完整权限下，E 盘原输出目录中的测试宿主仍无法创建系统临时目录或导入 PFX。在 E 盘另建输出目录也复现了 3 个 TLS 失败。用系统 dotnet 加载 testhost.dll 后 TLS 通过，但 Playwright 创建目录仍报 EPERM。两个项目改在 C 盘临时目录生成输出后，默认测试宿主即可完成验收。对照两处的产品及测试程序集、testhost.exe、testhost.dll 和 Playwright 的 node.exe，SHA-256 均相同。结果随程序运行位置变化，尚未定位到具体系统策略。

在本机已还原依赖的仓库根目录，可以用以下命令复验两个完整项目。

```powershell
$output = Join-Path ([IO.Path]::GetTempPath()) ("ms-audit-" + [guid]::NewGuid().ToString("N"))
dotnet test MS.Microservice.Documents/test/MS.Microservice.Documents.Rendering.Tests -c Release --no-restore "-p:BaseOutputPath=$output/rendering/"
dotnet test test/MS.Microservice.Notifications.Tests -c Release --no-restore "-p:BaseOutputPath=$output/notifications/"
```

本地证据位于 `artifacts/fullaccess-1214/`。其中 `comparison.tsv` 为逐项核对，`location-comparison.csv` 为文件哈希，`rendering-normal.trx` 与 `notifications-normal.trx` 为完整项目结果。此前失败记录按时间保留。

### 全解复验

使用 SDK 11.0.101 和已还原依赖。临时 MSBuild 配置只为这两个测试项目指定 C 盘输出目录。全解由系统 dotnet 加载 testhost.dll。构建与测试均返回 0，构建无警告、无错误。配置仅用于这次运行，仓库默认路径未变。以下命令在本机 PowerShell 中复现相同设置。

```powershell
$root = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("ms-audit-" + [guid]::NewGuid().ToString("N")))
$props = Join-Path $root.FullName 'audit-outputs.props'
@'
<Project>
  <PropertyGroup>
    <BaseOutputPath Condition="'$(MSBuildProjectName)' == 'MS.Microservice.Documents.Rendering.Tests'">$(MSBuildThisFileDirectory)bin/</BaseOutputPath>
    <BaseOutputPath Condition="'$(MSBuildProjectName)' == 'MS.Microservice.Notifications.Tests'">$(MSBuildThisFileDirectory)notifications/</BaseOutputPath>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $props -Encoding utf8
$outputArg = "-p:CustomBeforeMicrosoftCommonProps=$props"
$launcher = (Get-Command dotnet).Source
dotnet build MS.Microservice.slnx --no-restore -c Release $outputArg
if ($LASTEXITCODE) { throw 'Release build failed' }
dotnet test MS.Microservice.slnx --no-build -c Release $outputArg --logger trx --results-directory (Join-Path $root.FullName 'results') -- "RunConfiguration.DotNetHostPath=$launcher"
```

完整运行的本地记录在 `artifacts/fullaccess-1214/full-build.log`、`full.log`、`full/*.trx` 和 `full-comparison.tsv`。此轮结果不保证原 E 盘默认路径下也能直接通过。

## 15 项失败的首次复查

**PARTIAL**。原 15 项中，ZIP 与 Windows Job 已通过，10 项 HTML 渲染与 3 项 SMTP TLS 在本机 VSTest 下仍失败。以下为分项目运行及定向复验，不合并为新一轮全解测试数字。未更改系统策略、浏览器沙箱、证书校验或产品超时。

| 原失败 | 定位与处理 | 本轮验证 |
| --- | --- | --- |
| ZIP 目录移动 1 项 | Lab 用例单独运行第二次也失败。排除 Web 和 ZIP 后，普通目录写入、关闭再移动，沙箱内 40/200、外部 6/60 次短暂拒绝访问，均可重试成功，具体占用者未知。[最终移动](../../../src/MS.Microservice.Core/IO/ZipArchiveHelper.cs) 在 Windows 仅对 0x80070005 且无竞争目标的情形最多重试两次，每次等 10 毫秒。保留取消、路径检查、原子移动和失败清理。 | PASS。最终构建后原 Lab 端到端用例连续 4 次通过。当前 Core 连续解压 200 次，逐文件比对内容，0 次失败、0 个暂存残留。新增短暂拒绝、持续拒绝与取消测试，原有竞争目标测试继续通过。 |
| Windows Job 1 项 | 未签名的临时脚本在断言前被拦截。[继承测试](../../../MS.Microservice.Documents/test/MS.Microservice.Documents.Rendering.Tests/HtmlPdfRendererTests.cs) 改用 [ProcessFixture](../../../test/ProcessFixture/Program.cs)。初版读取标准错误直至 EOF，活跃子进程可能保留管道句柄，10 秒后取消。现读取一行 PID，验证父退出、子存活、终止后进程数归零。 | PASS。Documents 模块构建后连续通过 3 次，全解重建后再次通过。 |
| HTML 渲染 10 项 | Edge 158 上 10 项仍超时，本次未重现之前两次清理拒绝访问。直接用随包 Playwright 运行离线最小对照，启动和创建上下文成功，创建空白页超时，未执行 HTML 加载与打印。Chrome 158 对照在启动时退出。 | BLOCKED。可脱离项目代码重现，优先核对宿主的浏览器运行条件。具体限制尚未定位，未证明实际 PDF 渲染步骤正确。 |
| SMTP TLS 3 项 | [测试证书生成](../../../test/MS.Microservice.Notifications.Tests/Email/SmtpEmailSenderTests.cs) 在 VSTest 下导入 PFX 拒绝访问，尚未建立 SMTP 连接。同一 .NET 11.0.1、Release DLL 和运行配置用 dotnet exec 直接执行原方法，隐式 TLS、STARTTLS 和拒绝不可信证书均通过。 | BLOCKED。已定位到测试宿主差异，未确认权限来源。直接调用不能替代 VSTest 验收。 |

### 复验命令与本地证据

- `dotnet restore MS.Microservice.Documents/test/MS.Microservice.Documents.Rendering.Tests --configfile nuget.config` 在沙箱内遇到 NU1301，宿主还原成功。并行构建时测试宿主锁定 DLL，等待退出后重新执行 `dotnet build MS.Microservice.Documents/MS.Microservice.Documents.slnx --no-restore -c Release` 和 `dotnet build --no-restore -c Release`，均为 0 警告、0 错误。
- `dotnet test <项目> --no-build -c Release` 使用仓库内独立 TEMP 和 TMP。Core 1,146 通过，Lab 454 通过、15 跳过，Processes 22 通过。Architecture 首次发现 Documents 模块解决方案遗漏测试项目依赖，补齐后 46 通过。Notifications 87 通过、3 失败。Rendering 整组 88 通过、11 失败、6 跳过，其中 Job 随后修正并单独复验成功。
- 原始结果在本地 `artifacts/` 下的 `follow-results/*.trx`、`follow-render-results/render.trx`。Architecture 与 Job 的后续结果分别见 `follow-final-Architecture.log` 和 `follow-final-job.log`。对照记录见 `follow-zip*-probe.log`、`follow-zip-run.log`、`follow-browser-stages.log`、`follow-chrome-stages.log` 和 `follow-smtp-result.log`。

## 首轮已修复

- [Core 异步组合](../../../src/MS.Microservice.Core/Functional/FAsync.cs) 原先会在取消时调用备选操作或读取 Result。现在 OrElse、Recover、双回调 Map、Select 保留取消状态与令牌，故障回调仍收到完整 AggregateException。已完成的任务可能同步执行回调。修复前 4 个取消测试失败，修复后 Core 1,143 个测试通过。
- [Lab 用户仓储](../../../samples/Lab/MS.Microservice.Lab.Persistence/Repository/UserRepository.cs) 在改变 EF 跟踪状态前检查取消。修复前取消测试未抛异常。移除多余的异步包装后，参数和取消异常会在调用时同步抛出。
- [修改命令](../../../samples/Lab/MS.Microservice.Lab/Application/Commands/UserModifyCommandHandler.cs) 将身份查询从构造阶段移到 Handle 开头并传入令牌。保存返回 false 时报告失败。角色 ID 改用 HashSet，避免为每个请求角色扫描完整列表。公开签名保留。
- 删除 Lab 中无调用的两个私有种子方法，其中一个含硬编码账号，另一个只抛出未实现异常。移除 4 个 Finder 元数据文件并加入忽略规则。

## 首轮待核实项（前三项的最新结论见上文）

1. **高**　[HTML 渲染](../../../MS.Microservice.Documents/src/MS.Microservice.Documents.Rendering/RenderWorkerSupervisor.cs) 有 10 个浏览器相关失败，包括超时和清理时文件被占用。Unicode 分页单测独立运行仍在 30 秒超时。需在可正常运行 Chromium 的 Windows 环境对照工作进程退出和文件占用记录。另 1 个进程继承测试因本机拒绝未签名的测试脚本而受阻。
2. **中**　[SMTP](../../../test/MS.Microservice.Notifications.Tests/Email/SmtpEmailSenderTests.cs) 3 个 TLS 测试均在导入临时证书时拒绝访问，独立运行仍失败。需在允许 Schannel 使用临时密钥容器的环境复核。
3. **中**　[ZIP 解压](../../../src/MS.Microservice.Core/IO/ZipArchiveHelper.cs) 第 152 行移动目录时有一次拒绝访问。独立复跑通过，尚不能确定是否存在并发占用。保留原子移动。
4. **中**　[用户领域服务](../../../samples/Lab/MS.Microservice.Lab.Domain/Services/UserDomainService.cs) 的 UpdateUserAsync 会再次按账号查询上层已加载的用户。两条修改路径都存在重复查询。去重前需验证并发修改时对最新状态的要求，以及新增角色的 EF 跟踪状态。
5. **中**　[EitherExtensions.TryAsync](../../../src/MS.Microservice.Core/Functional/EitherExtensions.cs) 捕获所有异常，取消也会转为 Left。改变此公共约定会影响调用方的错误分支，需先界定哪些入口应透传取消。
6. **低**　[旧种子入口](../../../samples/Lab/MS.Microservice.Lab/Infrastructure/ActivationDbContextSeed.cs) 和 [MigrateDbContext](../../../samples/Lab/MS.Microservice.Lab.Infrastructure/Host/Microsoft/AspNetCore/Extension/IHostExtensions.cs) 仍含 EnsureCreated。未找到仓库内调用，未发现启动时执行。删除公开入口前需核对外部消费者，数据库变更继续使用 DatabaseMigrator。

## 首轮验收

SDK 11.0.101，复用本机已还原依赖。原沙箱 testhost 启动失败。首次运行全解 609 项失败，其中 548 项直接报告拒绝访问。将 TEMP 和 TMP 设为仓库内独立目录后重新构建测试。以下计数保留整轮原始结果。

| 命令或复验范围 | 结果 |
| --- | --- |
| dotnet build --no-restore -c Release | PASS，0 警告，0 错误 |
| dotnet test --no-build -c Release | FAIL，52 个测试程序集，3,910 通过，15 失败，160 跳过 |
| Lab 仓储、修改命令、ZIP 复验 | PASS，19 通过 |
| Notifications 独立复验 | 87 通过，3 项证书权限受阻 |
| Unicode 分页独立复验 | FAIL，1 项超时 |

本地原始输出保留在 artifacts 下的 audit-local-build.log、audit-local-tests.log、audit-lab-recheck.log、audit-smtp.log 和 audit-render.log。未修改系统策略或放宽断言。
