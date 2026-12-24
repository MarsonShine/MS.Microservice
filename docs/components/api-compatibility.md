# 公共 API 兼容性检查

可复用组件的公开 API 与固定提交生成的 NuGet 包比较。[基线配置](../../build/api-baseline.json)记录完整 Git SHA 和入口模块。脚本检查原始提交和当前入口的全部项目依赖，删除项目引用不会取消对旧依赖的保护。代码删除公开成员、改变签名或收窄可见性时，SDK 的 ApiCompat 检查会失败。兼容地增加成员允许通过，参数改名检查也已启用。

## 执行

在仓库根目录使用 PowerShell 7。CI 使用下列默认门禁和自检。

```powershell
./build/validate-api-compatibility.ps1
./build/validate-api-compatibility-self-test.ps1

# 只检查所列入口及其依赖闭包
./build/validate-api-compatibility.ps1 -Modules @('MS.Microservice.Core', 'MS.Microservice.AI.Core')
```

主报告为 `artifacts/validation/api-compatibility.json`，自检报告为 `artifacts/validation/api-compatibility-self-test.json`。用 `-ReportPath` 可以另存。主报告的 `baselineCommit` 是原始基线，判断某个包时看 `packages[]` 中该包的 `baselineCommit`。每个包都有 SDK 版本、打包退出码、日志路径和产物 SHA-256。候选包比较失败后会继续检查其余包，最后统一返回失败。报告中的临时目录保留构建输入和产物，排查时按包查看。

基线通过 `git archive` 解出，构建过程不会修改当前源码或创建工作树、分支。检查需要本地存在记录的提交，CI 应获取完整历史。每次检查均使用新的构建产物目录，包含独立的 `obj` 和 ApiCompat 验证标记，避免沿用上一次比较结果。

当前包直接从工作区构建，SDK 正常纳入新增编译文件，因此不要求修改已提交或新 `.cs` 已暂存。报告中的 HEAD 只是工作区的起点，不表示包完全来自该提交。检查期间应保持所选源码稳定，新增文件仍需正常审查。

`validate-module-consumption.ps1` 则继续从受控的 tracked 文件快照验证源码导出和包消费者。新增源码应明确暂存后再运行该检查，不能将忽略新文件的旧包验证作为新接口的验收。API 比较与实际包调用互补，前者不证明运行行为兼容。消费者说明见 [模块消费](consumption.md)。

## 当前支持范围

.NET 11 包默认以 `3a48c1b04d5783fef2d15f227e02f180e9779b97` 为固定基线。它包含依赖版本修复、Core 0.2 的 Rx 拆包和元组成员 `Current`。旧调用方可以在导入扩展命名空间后读取 `Curent`。早于该改名的 .NET 11 快照在比较 Rx 返回类型时会报告 CP0002。独立的 Core.Reactive 包现在也参加校验。导出的基线源码包含仓库构建目标、分析器和格式配置。

### AI 包的契约变更

[发布清单](../../build/module-tools.ps1)中的七个 AI 包都必须在 `modules` 中显式列出。按[决策 0005](../decisions/0005-ai-chat-package-contracts.md)，Abstractions、Core、QuestionGeneration 的 `contractChanges` 指向 P1 的 `e9251026f88d5650aee417926d0c5b93b00aa6e9`。该提交首次定义了 MEAI 公共接口。四个 Provider、Threading 及其余受保护包继续对照原始基线。同一次检查中，各个提交有独立的构建目录。使用 `-Modules` 只检查一个 Provider 时，其依赖仍各自采用对应的基线。

如需重现[七个 AI 包的历史差异](../validation/T-20261224-MEAI-P5-API/summary.md#historical)，在独立的 PowerShell 会话运行以下命令。

```powershell
. ./build/module-tools.ps1
$ai = @(Get-ReleaseModules) -like 'MS.Microservice.AI.*'
./build/validate-api-compatibility.ps1 -Modules $ai -OriginalBaseline
```

该命令将全部选中包及其依赖与 `3a48c1b` 比较，报告单独写入 `artifacts/validation/api-compatibility-original.json`。旧契约仍有 18 条不兼容诊断，命令会失败。逐项复核诊断和程序集，禁止将这些错误作为默认门禁的豁免清单。

### 旧目标框架

旧 .NET 10 基线 `883b907c733d75093f79a0fa20639023ac3167fd` 保留在配置的 `previousNet10Commit`，供追溯历史版本。仅支持 .NET 10 的应用需继续使用原来兼容的组件版本。升级时先迁移应用目标框架，再按下文处理 Rx 引用。当前检查不证明跨目标框架兼容性。

## 基线与例外

基线必须使用完整提交 SHA。脚本不会自动刷新 SHA，也不会生成兼容性豁免。不要用 `NoWarn` 或 `CompatibilitySuppressions.xml` 隐藏未经审查的破坏。基线提交不可用、受保护项目缺失或基线包无法生成时，应修正输入或环境，不能跳过比较后宣称通过。

有意破坏 API 时，先明确调用方、迁移方式和版本策略，保留改造前后的完整差异。单独审查受影响包和首次引入新契约的提交，在 `contractChanges` 中列出包名、提交及审查记录。每个包只允许选择一个当前基线，脚本会拒绝重复分配或缺失审查记录。不能为消除失败而直接推进基线。新增组件应在首次接受其 API 后显式纳入保护。

Core 从 `0.1.0` 升级到 `0.2.0` 时，`IObservableExtensions` 移入可选的 `MS.Microservice.Core.Reactive` 程序集。直接使用这些扩展的项目需要添加包引用并重新编译。比较这两个版本时，预期的差异是 `lib/net11.0/MS.Microservice.Core.dll` 中 `T:MS.Microservice.Core.Extension.IObservableExtensions` 的 `CP0001`。复核时可用 `CompatibilitySuppressionFilePath` 显式传入仅匹配该类型、该程序集路径及基线比较的临时例外，其他诊断须单独检查。[Rx 扩展迁移步骤](../../src/MS.Microservice.Core/README.md#rx-扩展迁移)

自检与主门禁使用同一组 SDK 参数。相同 API 和兼容新增成员须通过，删除公开方法和修改参数名须分别非零退出并报告 `CP0002` 和 `CP0017`。还原或编译失败不能替代预期的 API 诊断。实现使用 SDK 自带的 [package validation](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/package-validation/overview)，不增加工具或运行时包。
