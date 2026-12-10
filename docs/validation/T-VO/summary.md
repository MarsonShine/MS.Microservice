# 多属性值对象生成器验收

2026-12-10 在 Windows、.NET SDK 11.0.101、Release 配置下执行。首个业务接入是 Reference 订单的 SKU 和数量，订单 ID、所有者和创建时间仍由聚合管理。[使用说明](../../../build/MS.Microservice.ValueObjects.Generator/README.md) · [订单规则](../../../samples/Reference/MS.Microservice.Reference.Domain/OrderLineSpec.cs)

| 验收项 | 命令与结果 |
| --- | --- |
| 迁移前基线 | 在 Reference.Domain.Tests 运行 `--filter FullyQualifiedName~OrderTests`，11 项通过。 |
| 实际项目引用 | MS.Microservice.ValueObjects.Tests 通过 analyzer 项目引用编译 UtcTimeWindow，5 项通过。覆盖 UTC 规范化、相等和反序边界、字典键查找、引用成分的空值与异常传播。 |
| 独立包消费 | `pwsh -File build/verify-value-objects.ps1` 在仓库外从本地源安装 0.1.0 包，另一程序集成功调用生成的工厂。包中唯一 DLL 位于 analyzers/dotnet/cs，应用输出中没有生成器 DLL。二属性时间窗口生成 46 行，四个必填字符串生成 60 行。 |
| 编译诊断 | 同一脚本的负例编译在手写的显式和目标类型推断构造调用处各报一次 VO003。缺少 partial、自定义构造器、成员冲突、可写成分和验证参数错序分别触发 VO001、VO002、VO005、VO006 和 VO006。 |
| 增量缓存 | Roslyn 在同一驱动中替换无关语法树后，源码输出步骤标记为 Cached，生成文本相同。另验证了可空字符串和整数，以及不同大小写类型名共存。 |
| 还原与构建 | `dotnet restore MS.Microservice.slnx --configfile nuget.config` 与 `dotnet build MS.Microservice.slnx --no-restore -c Release -m:4` 通过，0 警告、0 错误。 |
| 业务与依赖回归 | 用 `dotnet test --no-build -c Release` 执行 Reference.Domain.Tests（21 项）、Reference.Persistence.Tests（6 项）、Reference.Web.Tests 的 InvalidOrderCanReuseItsKeyAfterCorrection（1 项）、Architecture.Tests 的 ComponentBoundaryTests（13 项）。全部通过，加上生成器消费测试共 45 项。 |
| 容器构建输入 | `pwsh -File build/validate-build-layout.ps1` 验证 Docker 还原依赖图中的 18 个项目。 |

订单对 SKU 去空白一次，随后使用已验证的 SKU 和数量填充原有实体字段。领域测试核对了空 SKU 与非法数量同时出现时的错误消息。SQLite 测试覆盖订单保存和回读，HTTP 用例核对非法输入返回 400 并允许纠正后复用幂等键。
