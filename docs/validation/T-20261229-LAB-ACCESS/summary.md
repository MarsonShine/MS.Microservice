# Lab 授权复查与六阶段验收

2026-12-29，任务 `T-20261229-LAB-ACCESS`。起点为上一轮九次提交后的 `bd11246`。升级已有环境先看 [Lab 认证和管理权限](../../../samples/Lab/MS.Microservice.Lab/README.md#lab-认证和管理权限)。

## 六个阶段

| 阶段 | 改动 | 验收重点 |
| --- | --- | --- |
| 1 · `0e42b1c` | 按账号维护会话版本，保护可分配角色或重置密码的角色 | 改密、停用、全端注销后拒绝旧令牌。禁止自改角色、转授受保护的角色或接管受保护账号 |
| 2 · `461b6f0` | 把订单归属写入创建事件和快照，限制消息审计 | 创建者、其他用户和管理者分别验证。旧订单无可靠归属时仅管理者可用 |
| 3 · `de92abf` | 两条用户修改路由调用同一应用服务 | 校验、权限、查无用户及保存结果一致。Wolverine 只转交请求和结果 |
| 4 · `f25c9ba` | 策略、权限清单和查询共用登记表 | 权限只接受精确存储的规范码。未知路径直接拒绝，旧别名经显式迁移生效 |
| 5 · `4f278a5` | 只查询涉及的角色，复用已跟踪实体 | 查重使用存在性查询，不加载全部角色和动作。注销只更新本账号的会话版本 |
| 6 · 本次提交 | 精简宿主注册和旧入口，补全输入校验与教学接口保护 | 消除重复仓储注册，校验密码编码，限制独立 SQL 教学接口，复测兼容性和迁移 |

## 运行时的约束

1. Bearer 校验签发者、受众、算法、签名及有效期后，要求 `id` 和 `sub` 唯一且指向同一本地账号。数据库验证账号可用且 `token_version` 一致。`NameIdentifier` 沿用此身份和签发者，租户、缓存、订单和审计无需各自推断操作者。
2. RBAC 只使用当前成员关系与令牌角色 ID 的交集，单次权限决策使用存在性查询。删除角色后，下一次授权不再具备该角色权限。恢复相同 ID 后仍在有效期内的令牌可以再次匹配。若要终止已有会话，同时执行全端注销。当前请求已完成的授权不会被追溯中断。
3. 两个修改入口都要求提交完整的 `roles` 数组。缺失、`null` 或含空元素返回 400，`[]` 明确清空。角色变化检查原角色和目标角色，防止通过清空角色绕开保护。持有者保留原角色时可以修改本人的密码。建号和修改的 `passowrd` 字段沿用原拼写，编码无效返回 400。
4. 创建订单要求 `orders.create`。读取和修改按创建者 ID 判断，其他用户必须持有 `orders.manage`，无权时与订单不存在一样返回 404。旧事件里的客户编号和昵称无法证明归属。消息审计与消息重放共用 `LabMessagingOperations`。
5. 教学建号要求 `users.create`，教学改密要求 `users.update` 和 `users.password.reset`。教学表独立于 Activation，使用 Identity 密码哈希器，改密同时检查旧密码及写入前的旧哈希。升级前清理教学表中的旧明文，使用虚构账号重新演练。该示例不迁移真实账号。

## 部署前检查

- 备份权限及角色关联，暂停相关写入，停用仍接受旧令牌的实例。设置 `ConnectionStrings__ActivationConnection`，在仓库根执行下方命令。架构变更只通过 DatabaseMigrator 应用，Web 启动不执行 DDL。
- 核对迁移报告中的冲突和未识别权限。管理员须单独持有相应用户管理权限。订单权限不会自动授予现有角色，默认演练管理员也不具备这两项权限。生产数据不得套用演练种子。
- 新实例启动后重新登录。旧令牌缺少版本号，会收到 401。只有哈希升级且密码未变时保留会话。回退时恢复权限映射，隔离旧实例并更换签发密钥，避免被撤销的旧令牌重新生效。
- 自行组合 Lab 的宿主先通过 `AddMicroserviceEfCorePersistence` 注册仓储。Autofac 不再覆盖它们。已移除旧 `Manage` 策略和未使用的 Cookie 登录、旧账号查找服务注册。自定义策略请使用已登记的权限码。公开的旧构造函数和示例类型留给原有调用方，宿主只走 Bearer 和数据库投影。

```powershell
dotnet run --project samples/Lab/MS.Microservice.Lab.DatabaseMigrator -- --context activation --normalize-lab-permissions
```

## 用户写入性能

比较第四阶段 `f25c9ba` 与本轮优化后的写入路径。两份 Release 产物分别核对了 Web、Domain、Infrastructure、Persistence 四个程序集。每轮都从同一 PostgreSQL 16.16 模板创建新的本地副本。按旧、新、新、旧、新、旧、旧、新的顺序运行，避免单次测量和执行顺序左右结论。

| 场景 | 每次 SELECT（旧 → 新） | P50 毫秒（旧 → 新） | P95 毫秒（旧 → 新） |
| --- | ---: | ---: | ---: |
| 修改姓名和电话，保留 8 个角色 | 4 → 3 | 20.100 → 5.029 | 25.268 → 6.542 |
| 替换 8 个角色中的 1 个 | 3 → 2 | 8.703 → 5.869 | 20.257 → 6.997 |
| 建号并关联 1 个角色 | 4 → 2 | 5.150 → 4.603 | 6.507 → 6.001 |
| 建号且不分配角色 | 3 → 1 | 3.619 → 2.462 | 4.811 → 3.956 |

- Windows、本机回环、.NET SDK 11.0.101，串行调用用户应用服务。共 1,002 个角色，目标用户持有 8 个普通角色，每个角色有 16 个动作。每轮每种场景预热 12 次，再测 3 组各 80 次。每个版本每种场景合并 960 次记录，排序后取第 480 和第 912 个值。
- 每次先清空 EF 跟踪状态，用 `Stopwatch` 测量从输入校验到保存返回的耗时。每次断言顶层 SELECT 数和写入成功，轮末复核用户数和角色关系后回滚。SELECT 不含 DML 和 SQL 内部子查询。额外的授权检查与密码哈希使用固定替身，未计入 HTTP、JWT、真实哈希、网络及事务提交成本。
- 早期单次对照中，单角色建号的 P50 曾从 4.344 ms 上升到 4.483 ms。交错复测汇总后该场景也有改善，但 P95 仅相差约 0.5 ms。查询数量的下降更稳定。这些本机数据不能用于推算生产吞吐量。

[查询回归测试](../../../test/MS.Microservice.Lab.Tests/Persistence/UserPermissionReaderTests.cs)约束登录、权限判断、写入和注销的查询形态。性能测量单独执行，测试不依赖固定耗时阈值。

## 验证与限制

| 检查 | 实际结果 |
| --- | --- |
| [Lab 测试](../../../test/MS.Microservice.Lab.Tests) | Release 539 通过、0 失败、15 跳过。逐项对照 `bd11246` 的记录，推理 5 项、媒体 1 项、渲染 2 项、视频 7 项，跳过清单未改变 |
| [架构测试](../../../test/MS.Microservice.Architecture.Tests) | Release 47 通过、0 失败 |
| [两条修改路由](../../../test/MS.Microservice.Lab.Tests/Core/Web/Infrastructure/UserModifyEndpointTests.cs) 与 [授权测试](../../../test/MS.Microservice.Lab.Tests/Core/Web/Infrastructure/LabAuthorizationTests.cs) | 检查拒绝后的用户和角色数据、真实编辑人、受保护账号、改密与注销。无效 Base64 初次复现 MVC 读取属性时抛出异常，修复后 3 个入口均返回 400 |
| [PostgreSQL 测试](../../../test/MS.Microservice.Lab.Tests/Persistence/LabUserQueryTests.cs) | 管理列表查询通过。教学表先复现明文写入，修复后可验证哈希，错误旧密码不修改记录，正确改密后原密码失效 |
| HTTP 联合演练 | TestServer 加载 Lab 服务、Autofac 和 Wolverine，连接独立 PostgreSQL 账号库与事件库。验证登录、缓存隔离、建号、两条修改路径、改密、旧令牌失效、全端注销和教学接口权限。订单创建时提交其他账号的标识未改变归属，其他账号读写均为 404，有授权者成功确认。核对 3 条订单事件的类型和操作者 |
| 显式迁移 | 含已有用户的旧库升级后复测，新库连续执行两次迁移和种子，均成功。[会话版本迁移](../../../samples/Lab/MS.Microservice.Lab.Persistence/Migrations/Activation/20261229123027_AddLabTokenVersion.cs)为已有用户添加初值为 0 的 `TokenVersion` 列。演练库规范化复跑报告 0 条修改 |
| 迁移模型一致性 | 复现 SqlSugar 先初始化时旧时间映射导致的误报。在 PostgreSQL 显式沿用现有时间列类型，分别在默认、旧时间开关、SqlSugar 先初始化三个独立进程检查，均无待迁移变更。没有为此变更数据库列 |
| API 对比 | 使用 .NET SDK ApiCompat 对照 `bd11246` 和最终四个 Lab 程序集，公开 API 和参数名检查通过，反向对照能检出新增成员。HTTP 演练与测试使用的四个程序集文件哈希一致。此项未验证所有外部调用方或旧依赖注入注册行为 |

复测时使用已初始化 `--seed-lab-users` 的独立 `ms_lab_*` PostgreSQL 数据库，将连接串放入 `LAB_RBAC_TEST_CONNECTION`。教学密码测试在演练库内创建随机命名的 schema 和测试表，结束时删除，需要创建 schema 的权限。未设置连接串时 PostgreSQL 用例会跳过。还原依赖后在仓库根目录运行以下命令。

```powershell
dotnet test test/MS.Microservice.Lab.Tests --no-restore -c Release
dotnet test test/MS.Microservice.Architecture.Tests --no-restore -c Release
```

HTTP 演练中程序集扫描提示缺少 `Oracle.ManagedDataAccess.Azure` 和 `LameDLLWrap`。本轮验证的 PostgreSQL 路径通过。未验证 Oracle、音频编码、跳过的媒体功能或线上部署。
