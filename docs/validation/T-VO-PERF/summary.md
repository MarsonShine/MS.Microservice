# 值对象生成器 0.1.1 自检与测量

## 正确性

旧版在类型内部调用 `new Interval((dynamic)3, 1)` 时跳过 VO003，实际创建了起点大于终点的区间。Roslyn 将这种表达式归为动态对象创建。0.1.1 在能访问私有构造器的类型及其嵌套类型中检查两种创建操作，覆盖目标类型推断、分文件 partial 和动态实参。其他生成工具产生的成员沿用 Roslyn 的生成代码排除规则。

另有三个声明问题。显式实现 `IEquatable<当前类型>.Equals` 可以让字典采用与生成运算符不同的相等规则，现由 VO005 定位到该成员。实现其他类型的相等接口仍然可用。`extern` getter 没有可供构造器赋值的存储，同名的用户类型也可能冒充不可变的 BCL 标量。生成器现在核对成分的自动属性存储及框架类型身份，两类非法声明均报告 VO006。

## 编译时

Windows，SDK 11.0.101，.NET 11.0.1，SDK Roslyn 5.12。基线来自修改前保存的 0.1.0 DLL（SHA-256 前 16 位 `184F5BBA1CD97C46`）。两版使用相同输入，表中时间与分配分别取中位数。时间会受主机负载影响。

**生成器。** 64 个类型各含四个成分，各占一棵语法树。首次运行使用新驱动，编辑场景复用上次生成结果。输入已解析，关闭分层编译，旧新交错，预热 3 轮、测量 15 轮，计入调用线程的托管分配。模型按实际成分数分配，提取成分时避免多次枚举，源码直接写入缓冲。每个加载的生成器至多保留一个容量 4,096 字符的缓冲，超限的缓冲随本次输出释放。

| 生成场景 | 0.1.0 ms | 0.1.1 ms | 0.1.0 B/轮 | 0.1.1 B/轮 |
| --- | ---: | ---: | ---: | ---: |
| 首次生成 | 56.41 | 42.08 | 2,478,328 | 1,942,328 |
| 改无关源码 | 50.61 | 44.75 | 1,568,912 | 1,463,168 |
| 改一个类型的成分 | 48.42 | 44.90 | 1,623,288 | 1,500,488 |

使用最终 DLL 再运行一组 15 轮，首次生成耗时为 37.45 → 36.58 ms，分配为 2,478,816 → 1,942,776 B。两次测量均减少约 21.6% 分配；首次生成的耗时降幅随运行条件明显变化。

两版对无关编辑均复用 64/64 个源码输出，对成分编辑均复用 63/64 个。单独测量输出函数时，二属性类型从 7,672 降到 4,016 B/次，四个必填字符串从 12,592 降到 5,480 B/次。后者耗时从 5.79 降到 1.86 µs/次。并发驱动对短、长类型分别生成源码，192 份结果逐一与串行输出一致。

**VO003。** 在缺少验证钩子名称的编译中提前退出。其余编译只在相关类型作用域注册操作分析。工作负载包含 48 个普通类、1,536 次普通对象创建，混合场景额外加入一个有工厂调用和违规调用的值对象。关闭并发分析，旧新交错，预热 3 轮、测量 9 轮，记录整个分析驱动的进程托管分配。下表每轮使用新编译对象，包含首次符号查询；源文本解析在计时前完成。

| 分析场景 | 0.1.0 ms | 0.1.1 ms | 0.1.0 B/轮 | 0.1.1 B/轮 |
| --- | ---: | ---: | ---: | ---: |
| 无值对象 | 384.95 | 3.93 | 13,420,480 | 533,008 |
| 含一个值对象 | 257.64 | 154.09 | 13,775,960 | 10,785,496 |

无值对象时省去了大部分操作分析；混合输入仍有类型绑定和诊断成本。两行分别比较同一输入的新旧版本。[可编辑图表数据](vo003-allocation.vl.json)

![新编译对象每轮托管分配，无值对象从 13.42 降到 0.53 MB，含一个值对象从 13.78 降到 10.79 MB](vo003-allocation.svg)

## 业务运行时与内存

使用生成的 UtcTimeWindow 和四字符串类型，成功创建的实例写入静态字段以确保分配真实发生。关闭分层编译，预热 2 轮、测 7 轮，统计调用线程分配。相等比较新增同一实例的快速返回；运算符直接调用类型化 Equals。哈希继续使用成分值计算。

| 操作 | 0.1.0 → 0.1.1，ns/次 | 0.1.0 → 0.1.1，B/次 |
| --- | ---: | ---: |
| Create 成功 | 18.67 → 15.84 | 48 → 48 |
| TryCreate 规则失败 | 3.86 → 3.94 | 0 → 0 |
| Create 失败并抛异常 | 1,996.70 → 2,098.04 | 304 → 304 |
| 四字符串，同实例 Equals | 5.03 → 4.08 | 0 → 0 |
| 四字符串，异实例等值 Equals | 23.56 → 17.72 | 0 → 0 |
| 时间窗口，异实例不等 Equals | 4.65 → 5.34 | 0 → 0 |
| 时间窗口，GetHashCode | 5.27 → 6.15 | 0 → 0 |
| 等值键查字典 | 24.09 → 22.01 | 0 → 0 |

时间窗口成功创建时仍需分配一个 48 B 对象。失败的 TryCreate 在测试钩子返回字符串常量时为 0 B；调用方自行格式化错误文本会产生自己的分配。部分纳秒级路径本轮耗时上升，不能据此推算业务吞吐。

连续编辑探针让同一驱动交替处理 16 个有效声明和 16 个带 VO006 的声明。在第 32、128、256 次替换后保留当前驱动并触发完整 GC，两版在三个检查点均回收全部已替换语法树。此结果覆盖该编辑序列的托管对象存活情况；进程峰值工作集和实际 IDE 会话需要独立测量。

## 复测

基准分别位于 [编译和对象存活](../../../benchmarks/MS.Microservice.ValueObjects.Benchmarks/compiler/Program.cs)、[VO003](../../../benchmarks/MS.Microservice.ValueObjects.Benchmarks/analyzer/Program.cs) 和 [业务运行时及源码输出](../../../benchmarks/MS.Microservice.ValueObjects.Benchmarks/runtime/Program.cs)。下列命令从仓库根执行，两个 DLL 参数使用完整路径。运行时基准应对两个版本分别重建，以便业务样例使用相应版本生成的代码。

```powershell
$env:DOTNET_TieredCompilation = '0'
$voBefore = (Resolve-Path 'artifacts/vo-audit/baseline/MS.Microservice.ValueObjects.Generator.dll').Path
$voAfter = (Resolve-Path 'build/MS.Microservice.ValueObjects.Generator/bin/Release/netstandard2.0/MS.Microservice.ValueObjects.Generator.dll').Path
$voBench = 'benchmarks/MS.Microservice.ValueObjects.Benchmarks'
dotnet run -c Release --project "$voBench/compiler" -- $voBefore $voAfter
dotnet run -c Release --project "$voBench/compiler" -- --retention $voAfter
dotnet run -c Release --project "$voBench/analyzer" -- $voBefore $voAfter
foreach ($voDll in $voBefore, $voAfter) {
    dotnet build "$voBench/runtime" -c Release -t:Rebuild "-p:GeneratorDll=$voDll"
    dotnet "$voBench/runtime/bin/Release/net11.0/RuntimeProbe.dll" $voDll
}
```

整解 Release 构建 0 警告、0 错误。值对象 6 项、Reference 领域 21 项、持久化 6 项及订单 HTTP 纠错重试 1 项，共 34 项通过。`pwsh -File build/verify-value-objects.ps1` 在仓库外安装 0.1.1 包并运行，13 处负例诊断全部匹配。时间窗口生成 46 行，四属性类型生成 60 行，生成器 DLL 只位于包的 analyzer 目录。
