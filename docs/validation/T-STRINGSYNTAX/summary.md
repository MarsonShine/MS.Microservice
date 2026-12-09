# StringSyntax 契约和 Roslyn 工具验收

2026-12-09，Windows，基线 `0d20509`，.NET SDK `11.0.101`。

变更前，仓库的 C# 源码没有使用 `StringSyntaxAttribute`。Core 的正则和 JSON 包装方法已有明确语法。Excel 校验 CSV 换行符，Reference 在写审计记录时校验档案动作。标注复用这些规则的字符串常量，运行时验证继续处理来自外部的输入。

- `dotnet test test/MS.Microservice.StringSyntax.Analyzers.Tests -c Release` 通过 4 项。测试通过 Roslyn 工作区加载项目的分析器 DLL，实际请求引号内补全并应用修复，核对 CRLF、引号和反斜杠写回后的源码。
- `dotnet pack build/MS.Microservice.StringSyntax.Analyzers -c Release -o artifacts/string-syntax-feed` 生成 `MS.Microservice.StringSyntax.Analyzers.1.0.0.nupkg`。检查包内容，仅有一个位于 `analyzers/dotnet/cs` 的 DLL，没有运行时包依赖。Core 单独打包后，其 NuGet 元数据也没有工具依赖。
- 在仓库外新建调用项目，仅引用该工具包和已编译的 Reference.Domain DLL。构造 `ProfileChanged` 和使用 `with` 赋值时，`"profile.created"` 均可构建。替换成 `"profile.typo"` 后，构建在两处分别报告 `MSSTR001`，消息包含两个合法选项。
- Core 的 1,137 项、Reference.Domain 的 20 项及 Reference.Application 的 11 项 Release 测试通过。Core 在 Windows 子进程使用仓库的 `artifacts/feature-tests-temp` 作为 `TEMP` 和 `TMP`，确保测试可创建临时文件。
- `dotnet test test/MS.Microservice.Excel.Tests -c Release` 通过 169 项，19 项性能基准按项目配置跳过。
- 全解构建在 Messaging 回滚测试和 Lab 消息状态测试中各发现一处 `"created"`。两处均改用 `ProfileActions.Created`。`dotnet restore MS.Microservice.slnx --configfile nuget.config`、`dotnet build MS.Microservice.slnx --no-restore -c Release -m:4` 通过，构建输出为 0 个警告、0 个错误。
- `dotnet test test/MS.Microservice.Lab.Tests -c Release --no-build --filter FullyQualifiedName~LabMessagingStatusEndpointTests` 通过 3 项。Messaging 的回滚集成用例按仓库的开关跳过，本机 Docker 引擎不可用。受影响的测试共 1,344 项通过、20 项跳过。

另在独立进程中使用本机 Visual Studio 随附的 Roslyn 5.13 加载 Release DLL。参数和属性的空字符串、错拼字符串共四个位置均能列出候选并完成替换，两处无关语法均无自定义候选。此次未手动操作 Visual Studio 窗口。
