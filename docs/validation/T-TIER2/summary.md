# 进程内事件、URL 版本、租户隔离与基准试点验收

本地集成以 `51392897` 为起点，使用 Windows x64、.NET SDK 11.0.101 和 .NET 11.0.1。根解决方案以 `nuget.config` 还原后执行 Release 构建，0 警告、0 错误。

## 旧 Core 事件总线

四个旧类型均保留签名并产生 CS0618。旧包的行为测试覆盖按泛型声明类型投递、重复订阅、单次退订和发布中的快照。新包测试覆盖同短名事件、运行时类型和处理器作用域。独立消费者仅通过 NuGet 引用 EventBus，从 DI 解析总线，以基类变量发布派生对象，随后退订并再次发布。只有第一条消息被处理。[迁移对照](../../../src/MS.Microservice.Core/README.md#迁移旧进程内事件总线)

本地按 GitHub Packages 配置生成 Core 0.2.1 和 EventBus 0.1.0，后者的 nuspec 依赖 Core 0.2.1。按标签 `nuget-v0.2.1-rc.1` 预演统一发布，20 个包均为该标签版本，Core 在清单中排在 EventBus 前。两条链路的 Core 包都包含迁移说明。远端发包、消费者源可用性和旧类型删除窗口由发布方安排。

## 宿主与包消费

| 功能 | 集成后的验收 |
| --- | --- |
| URL 段版本 | Reference 的五组业务端点保留 v1、授权、限流和超时。测试宿主提供 v2，用自定义前缀验证 Swagger JSON、UI 的版本隔离和无版本端点。[版本控制验收](../T-TIER2-VERSIONING/summary.md) |
| 多租户 | 默认关闭。显式 Migrator 连续运行两次，保留已有笔记归属。Lab 在版本控制开启、关闭时分别运行同一组 HTTP 读写与删除断言。SQLite 验证同业务键、复合外键、无跟踪实体的写入和同步、异步保存。[多租户验收](../T-TIER2-TENANCY/summary.md) |
| 独立包 | 合并后的 CI 消费命令从 7 个入口导出 11 个项目，在仓库外还原本轮包。10 项行为检查通过，含 EventBus 注册至退订、租户授权后的 SQLite 读写、两套业务上下文的消息事务。新增源码使用独立临时 Git 索引参与导出。 |
| BenchmarkDotNet | 正式版 0.15.8 的 SDK 校验在 .NET 11 测量前退出。两个基准项目采用 0.16.0-preview.2，15 个 EventBus 场景和 8 个 Threading 场景分别在独立进程中产生有效的耗时与分配数据。完整数值和每操作分母见[试点测量](../T-TIER2-BENCHMARK/summary.md)。 |

## 集成回归与文档

集成树八套 Release 测试共 1,894 项通过，0 项失败，Lab 的 15 项外部工具与模型用例按配置跳过。Core、EventBus、Architecture、AspNetCore、Swagger、Reference.Web、Lab、MultiTenancy 分别通过 1,138、29、46、120、17、81、452、11 项。测试进程将 `TEMP` 和 `TMP` 指向仓库已有的 `artifacts/feature-tests-temp`。同一 DI 作用域内 32 个调用竞争绑定租户时，只有一个调用得到租约。

`python -m mkdocs build --strict` 与 `python build/docs_site/check_site.py artifacts/docs-site` 覆盖 438 篇文档、441 个 HTML 文件，438 篇均进入索引，0 个错误。Harness closeout 通过，另提示已有状态页较长。

## 兼容性和依赖

Core 的弃用前、后两份 net11.0 包经 SDK ApiCompat 比较通过，启用了参数名称检查。AspNetCore 的同框架包对照也通过。仓库固定基线 `883b907c` 需要此机缺少的 SDK 10.0.401，两个原版检查命令均返回非零；此前记录的 net10.0 到 net11.0 的目标变化仍待单独处理。[固定基线机制](../../components/api-compatibility.md)

`dotnet package list --project MS.Microservice.slnx --vulnerable --include-transitive --no-restore` 检出一项既有 High 公告，位置是 StringSyntax 分析器传递依赖的 `System.Text.Json 7.0.3`。[GHSA-hh2w-p6rv-4g7w](https://github.com/advisories/GHSA-hh2w-p6rv-4g7w)
