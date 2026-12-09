# StringSyntax 字符串候选

`[StringSyntax("MS.Choice", ...)]` 把一组区分大小写的合法字符串写入参数、属性或字段的元数据。C# 调用方加载本工具后，Visual Studio 可以在引号内列出候选，编译器会在常量拼错时报告 `MSSTR001`。

```csharp
using System.Diagnostics.CodeAnalysis;

var options = new ExportOptions { Format = "csv" };
System.Console.WriteLine(options.Format);

public sealed class ExportOptions
{
    [StringSyntax("MS.Choice", "csv", "json")]
    public string Format { get; init; } = "csv";
}
```

在普通或逐字字符串的引号中间按 **Ctrl+J**（编辑 → IntelliSense → 列出成员），可以选择 `csv` 或 `json`。把 `"cvs"` 写进赋值后，在波浪线上按 **Ctrl+.** 可选择替换值。分析器也会检查声明初始化器、可选参数默认值及命名实参，支持常量引用和能在编译期求值的拼接。对于运行时读入的字符串，继续在输入边界验证。

在 `Format = "` 或 `Pick("` 这样的常见位置，键入开引号或第一个字母就可以触发候选。引号前有注释或很长的空白时，可以手动按 **Ctrl+J**。

仓库里的 `CsvOptions.NewLine` 提供 `\r\n`、`\n`、`\r` 三种实际换行符。Reference 的档案变更事件提供 `profile.created` 和 `profile.updated`。Core 中的 JSON 与正则入口直接使用 BCL 的 `StringSyntaxAttribute.Json` 和 `StringSyntaxAttribute.Regex`，由 IDE 内置语言服务解释。

## 给另一个项目接入

本仓库内的 C# 业务项目通过根目录的 `Directory.Build.targets` 自动加载工具。仓库外可在本仓库根目录生成本地 NuGet 包。

```powershell
dotnet pack build/MS.Microservice.StringSyntax.Analyzers -c Release -o artifacts/string-syntax-feed
```

.NET 7 及以上目标框架自带 `System.Diagnostics.CodeAnalysis.StringSyntaxAttribute`。将生成包的目录作为 NuGet 源，在**写调用代码的项目**中添加下面的引用并还原。若标注和调用代码位于不同的程序集，标注随声明一起编译，调用方从元数据读取候选。使用集中包版本管理时，把 `Version` 放在 `Directory.Packages.props` 的 `PackageVersion` 中。

```xml
<PackageReference Include="MS.Microservice.StringSyntax.Analyzers" Version="1.0.1" PrivateAssets="all" />
```

在调用项目运行 `dotnet build -warnaserror:MSSTR001`，可以把非法常量作为构建错误处理。包只包含编辑器和编译器加载的分析器 DLL 以及说明文件。
