# Lab Web 认证、授权与查询验收

Lab 保留本地 JWT 和 RBAC。用户管理按业务权限码授权，两条修改路径共用角色变更和密码重置规则。按本地账号 ID 判断权限、资源归属和操作人。撤权依赖当前数据库状态，没有增加跨请求权限缓存。

升级前请按 [Lab 运行说明](../../../samples/Lab/MS.Microservice.Lab/README.md)迁移旧权限，核对管理员权限与本地签发配置。没有修改业务库或 Reference 宿主。

## 功能回归

| 验证内容 | 结果 |
| --- | --- |
| [HTTP 认证与资源归属](../../../test/MS.Microservice.Lab.Tests/Core/Web/Infrastructure/LabAuthorizationTests.cs) | 匿名访问管理接口返回 401，权限不足返回 403。停用、删除或主体冲突后，旧令牌不能使用。两个同名账号的缓存互相隔离，租户成员按可信签发者和本地 ID 匹配。 |
| [创建和修改](../../../test/MS.Microservice.Lab.Tests/Core/Web/Infrastructure/RoleAssignmentTests.cs) | 只有建号或编辑权限的用户不能变更角色，编辑他人资料也不能顺带重置密码。拒绝时不保存资料或角色变更。 |
| [Wolverine 修改入口](../../../test/MS.Microservice.Lab.Tests/Core/Web/Infrastructure/UserModifyEndpointTests.cs) | 通过 TestServer、Autofac、本地消息总线和 SQLite 复测。无效输入、目标不存在、无权变更、获准修改分别返回 400、404、403、200，并核对角色、姓名和修改人。 |
| [权限迁移与种子](../../../test/MS.Microservice.Lab.Tests/Persistence/LabIdentitySeedTests.cs) | 冲突时整批权限更新中止，重复初始化不接管现有账号。独立 PostgreSQL 升级库连续规范旧权限，第一次更新 1 条，第二次 0 条。 |
| [本地启动配置](../../../test/MS.Microservice.Lab.Tests/Core/Web/Infrastructure/InfrastructureProfileConfigurationTests.cs) | 启用本地脚本配置的 SQLSugar 分片时，Autofac 适配器 8.0.0 在构建容器时失败。9.0.0 能同时解析分片和权限读取服务。 |

普通修改入口保留原有 `Handle` 方法，Wolverine 通过单个 `UserModifyResult` 返回结果，避免把元组拆分后丢失成功或拒绝状态。宿主不再全局挂载无法绑定开放类型参数的两个示例中间件。用户命令仍执行显式校验，日志不再通过这两个中间件输出命令正文。参见 [Wolverine 的元组返回约定](https://wolverinefx.net/guide/handlers/cascading.html)和 [Autofac 适配器的按键服务支持](https://github.com/autofac/Autofac.Extensions.DependencyInjection/releases?after=v7.0.2)。

在单独的 PostgreSQL 演练库上，还用 TestServer 和 Lab 的 `AddCoreServices`、Autofac、Wolverine 配置验证了真实登录。普通读者不能建号或查看角色，管理员能读取 7 项管理权限、创建带角色的用户、清空角色并通过函数式接口重新分配。每一步都回读列表确认，读者与管理员的缓存值互相隔离。JasperFx 扫描程序集时报告未加载 `Oracle.ManagedDataAccess.Azure` 和 `LameDLLWrap`，本次请求都已完成。未验证 Oracle 或音频处理。

## 复测

在已执行 `--seed-lab-users` 的独立 `ms_lab_*` PostgreSQL 库上，将 `LAB_RBAC_TEST_CONNECTION` 设置为该库的连接串。未设置时，[管理查询测试](../../../test/MS.Microservice.Lab.Tests/Persistence/LabUserQueryTests.cs)会跳过。还原依赖后从仓库根目录执行下列命令。

```powershell
dotnet test test/MS.Microservice.Lab.Tests -c Release --no-restore
dotnet test test/MS.Microservice.Architecture.Tests -c Release --no-restore
```

本次 Release 回归中，Lab 506 项通过，架构 47 项通过，均无失败。Lab 跳过 15 项，逐项比对与修改前一致，涉及视频、媒体、推理和渲染。上表中的 PostgreSQL 登录演练和下文的负载测量独立执行。

## 决策是否一致

Release 下在同一个 PostgreSQL 16.16 实例上运行第二阶段 `a953b36` 和本次数据库投影实现。两版都先查询账号状态，再通过实际的 `IAuthorizationService` 执行 Lab 策略。每次请求都新建依赖注入作用域，对四种结果逐次断言。两个版本都通过了以下检查。

| 输入 | 期望结果 |
| --- | --- |
| 令牌和账号都拥有能读取用户的角色 | 允许读取 |
| 有效角色没有查看角色列表的权限 | 拒绝 |
| 令牌只声明数据库未授予的角色 | 拒绝 |
| 有权限读取清单 | 返回当前共有的角色和全部对应权限 |

## 角色数量对性能的影响

每名用户有 1、10 或 50 个角色，每个角色 20 项不同权限。16 个并发执行者循环交替上述四种请求，每档预热 5 秒，再测 3 轮，每轮 60 秒。下表分别取各指标的三轮中位数，箭头左侧为优化前。字节数用进程托管分配增量除以该轮操作数估算。

| 角色数 | P95 延迟（毫秒） | 吞吐量（次/秒） | 平均分配（字节/次） |
| ---: | ---: | ---: | ---: |
| 1 | 26.19 → 14.41 | 1,077 → 2,097 | 198,328 → 109,233 |
| 10 | 78.14 → 17.68 | 366 → 1,753 | 1,033,160 → 136,596 |
| 50 | 298.48 → 28.82 | 82 → 1,236 | 4,822,694 → 257,273 |

50 个角色时，混合请求的 P95 降低 90.3%，平均分配减少 94.7%，吞吐量为原来的 15.0 倍。读取清单仍然需要返回每条权限，因此角色多时成本仍会上升。

![不同角色数量下优化前后的授权 P95 延迟](latency.svg)

[三轮原始数据和 Vega-Lite 图表定义](latency.vl.json)

## 变化来自哪里

单项决策始终执行两条 SQL，第一条确认账号有效，第二条判断是否具有权限。原实现加载整个用户、角色和动作集合后再复制快照。现在数据库用 `EXISTS` 判断同一角色是否同时满足用户、令牌和权限条件。清单请求另有一条投影查询。

预检时用 EF Core 的 `DataReaderDisposingEventData.ReadCount` 累加各命令的读取次数。50 个角色时，单项决策从 1,003 次降到 4 次，清单请求从 2,004 次降到 1,005 次。该计数包含读取结束的检查。查询形态、取消传播、无实体跟踪和密码升级由 [UserPermissionReaderTests](../../../test/MS.Microservice.Lab.Tests/Persistence/UserPermissionReaderTests.cs) 覆盖。

本机 Windows、.NET SDK 11.0.101、Release、回环连接。测量不含 HTTP、签名验证、登录或远程网络延迟。基线已经启用账号状态检查。工作站没有做 CPU 隔离，复测期间有图表工具安装等后台活动，单轮延迟存在波动。这些结果仅适用于本机负载。未登记的旧动态路径仍走兼容查询，未纳入本次性能测量。

## PostgreSQL 查询计划

用 EF Core 实际发出的 SQL 和参数在同一演练库运行 `EXPLAIN (ANALYZE, BUFFERS)`。50 个角色的账号命中权限时，账号检查使用 `PK_Users`，权限查询返回一个布尔值。动作表共有 1,220 行，命中时顺序扫描后保留 3 行，权限查询执行时间为 0.265 毫秒。未授予的权限扫描后保留 0 行，用时 0.161 毫秒。查询 1,000 个权限的清单用时 1.468 毫秒。

以上是单次数据库执行时间，不含网络和应用处理。当前样本不足以证明新增索引能改善端到端延迟。若实际动作表明显增长，先复测拒绝路径的执行计划、缓冲区读取和 P95，再评估 `Actions.Path` 索引。
