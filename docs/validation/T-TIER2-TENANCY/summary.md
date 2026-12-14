# Lab 共享表多租户验收

2026-12-11，Windows，SDK 11.0.101，Release。基线为 `51392897`，验证内容包含其上的多租户工作树改动。运行入口见[模块 README](../../../MS.Microservice.MultiTenancy/README.md)，行级约束见[隔离设计](../../../MS.Microservice.MultiTenancy/docs/shared-table-isolation.md)。

| 检查 | 结果 |
|---|---|
| 多租户模块测试项目 | 11 通过，0 失败，0 跳过。SQLite 实库覆盖同编号、同步与异步保存、脱离跟踪的修改和删除、父笔记与键篡改。已认证主体、可信发行方、来源冲突、健康端点、并发后台作用域和缓存 scope 有独立断言。 |
| Lab 测试项目，过滤 `FullyQualifiedName~TenantNotesTests` | 3 通过，0 失败，0 跳过。验证关闭时无服务注册、迁移重跑保持两租户原始数据、拒绝其他数据库，并从 HTTP 入口读写、覆盖和删除同编号笔记。 |
| Architecture 测试项目，过滤 `FullyQualifiedName~ComponentBoundaryTests` | 14 通过，0 失败，0 跳过，包含模块解决方案的项目和依赖闭包。 |
| `dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -c Release -- --context tenant-notes --database <专用绝对路径>` | 首次运行和以 `--no-build` 重跑各退出 0。 |
| `./build/validate-module-consumption.ps1 -Modules @('MS.Microservice.MultiTenancy.AspNetCore','MS.Microservice.MultiTenancy.EFCore')` | 独立临时 Git 索引导出三个源码项目，仓库外生成三个包，源码构建 0 警告、0 错误。外部消费者用包注册中间件和 EF 上下文，为两个租户写入同一键并读取各自记录。`tenancy.authorized-relational-isolation` 通过。 |
| MkDocs 严格构建及 `check_site.py` | 独立工作树中的 433 篇文档全部收录，436 个 HTML，0 个错误。在 Edge 预览中检查了技术说明的时序图及导航。 |

用已有匿名业务过滤器复测时，EF Core 10.0.15 在建模阶段拒绝混用命名与匿名过滤器。适配器现在保留匿名形式，将业务条件与按上下文取值的租户条件合并为一个谓词；上述模块和消费测试已在修复后重跑。独立消费宿主的临时目录放在仓库外，以免继承仓库的中央包版本。

同一个 DI 作用域允许成功绑定一次。复核时发现旧实现先读布尔值再设置租户，两个并发调用可能各自取得租约。`TenantScope.Open` 改用一次原子比较交换绑定，租约释放后该作用域仍不可再次绑定。32 个调用在同一开始信号后竞争同一作用域，回归用例检查成功租约数、对应租户、释放后的读取和重新绑定。模块 11 项及仓库外消费探针均已在修复后重跑。
