# MS.Microservice.ValueObjects.Generator

用于 .NET 11 项目的编译期工具。安装此 NuGet 包，或用 `OutputItemType="Analyzer" ReferenceOutputAssembly="false"` 引用生成器项目。工具在编译时注入内部标记属性，运行时只使用业务程序集和 BCL。

```csharp
using System;
using MS.Microservice.ValueObjects;

[ValueObject(nameof(Start), nameof(End))]
public sealed partial class UtcTimeWindow
{
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }
    public TimeSpan Duration => End - Start;

    private static string? NormalizeAndValidate(ref DateTimeOffset start, ref DateTimeOffset end)
    {
        start = start.ToUniversalTime();
        end = end.ToUniversalTime();
        return start < end ? null : "Start must be earlier than End.";
    }
}
```

`[ValueObject]` 或 `[ValueObject()]` 自动选择类型的所有公开实例属性。顺序按源文件路径的序号比较，再按文件内的声明位置。静态属性不参与。推断出的成分仍需满足 2–4 个、只读自动属性和标量类型的限制。公开计算属性会触发 VO006，可改用显式清单只列出要存储的属性。

显式传入 `nameof(...)` 时沿用参数清单的顺序。两种写法的成分顺序都决定工厂与验证方法的参数顺序。同类型成分换序会改变位置实参的含义。验证方法的参数名将属性名首字母改为小写。标记类型须为顶层、非泛型的 `sealed partial class`。请为类型启用可空引用类型标注。

成分可以使用布尔值、字符、内置整数和浮点数、`decimal`、字符串、枚举、`Guid`、`DateTime`、`DateTimeOffset`、`DateOnly`、`TimeOnly` 或 `TimeSpan`，也支持这些类型的可空形式。计算属性可以从已有成分派生。

`TryCreate(start, end, out var value, out var error)` 在规则返回 null 时构造对象。业务失败返回 false、空对象和错误消息。`Create(start, end)` 对同一失败抛出 ArgumentException。验证方法中的意外异常向调用方传播。非空引用在验证前及规范化后检查。相等运算、IEquatable 和 GetHashCode 均使用规范化后的成分值。

声明不符合要求时，编译器会报告 VO001（类型）、VO002（构造器）、VO005（保留成员）或 VO006（成分与验证方法）。VO005 也会拒绝手写的显式 `IEquatable<T>.Equals`（T 为当前类型），以保证字典与生成运算符共用相等规则。VO003 会标记手写代码中直接调用生成构造器的位置，包括嵌套类和使用 dynamic 实参的调用。通过 Create 或 TryCreate 构造可确保规则执行。库不提供 ORM 或序列化适配。

仓库验收命令为 `dotnet test test/MS.Microservice.ValueObjects.Tests -c Release` 和 `pwsh -File build/verify-value-objects.ps1`。
