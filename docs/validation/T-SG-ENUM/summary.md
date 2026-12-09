# 搜索变更类型的格式化

2026-12-09 在 Windows x64、Intel Core i5-9400、SDK 11.0.101 和运行时 .NET 11.0.1 上测量。检出基线为 `e1ed483`，搜索模块保持该版本的实现。生成器固定为预发布版。[NuGet 包说明](https://www.nuget.org/packages/NetEscapades.EnumGenerators/1.0.0-beta21)

```powershell
dotnet run -c Release --project benchmarks/MS.Microservice.Search.Benchmarks -- --enum-formatting
```

命令退出码为 0。三种方法对 `Upsert`、`Delete`、`42`、`-1` 得到的文本逐一相同。已定义组交替读取更新和删除，未定义组交替读取 42 和 -1。每组预热一百万次，再运行七轮，每轮一百万次，通过结果的首字符校验循环输出。表中时间与当前线程分配量均取七轮中位数，包含各方案共用的循环和委托调用。

| 方法 | 已定义值 ns/次 | 已定义值 B/次 | 未定义值 ns/次 | 未定义值 B/次 |
| --- | ---: | ---: | ---: | ---: |
| `value.ToString()` | 20.02 | 24.0 | 46.05 | 40.0 |
| `Enum.GetName(value) ?? value.ToString()` | 18.42 | 0.0 | 37.14 | 40.0 |
| `value.ToStringFast()` | 6.47 | 0.0 | 23.19 | 16.0 |

对搜索 API 可构造的两种变更，泛型 `Enum.GetName` 和生成方法均达到每次 0 B，生成方法的单次调用耗时最低。一次索引变更只格式化一次类型，随后还要计算文档指纹并写入索引。本次测量只覆盖格式化调用，对整个索引写入的收益仍未知，因此本次将生成器用在基准项目中。机器未隔离背景负载，纳秒数用于同一轮次内的比较。
