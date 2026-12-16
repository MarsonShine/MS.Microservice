# 2026-12-16 仓库排查与修复

后续任务 T-20261216-CLOSE 已处理首轮保留项。最终整解通过 3,971 项、失败 0 项、跳过 160 项。下文保留首轮失败记录，最终验收见文末。

以 `ce8fbce` 为起点，清点 2,374 个跟踪文件，静态扫描 2,102 个文本文件，其中 1,264 个 C# 文件。核对 149 个项目文件及其引用路径，并针对命中的问题追踪注册、调用方、测试和配置。没有逐行人工审阅全部源码，静态扫描不能排除动态加载或外部调用。

## 已修复

| 范围 | 问题和处理 | 验证重点 |
| --- | --- | --- |
| Lab 分库 | [客户端提供器](../../../samples/Lab/MS.Microservice.Lab.Persistence/SqlSugar/Advance/Sharding/UserSpecificSqlSugarClientProvider.cs) 原来固定使用用户 0。现在按已认证身份的正整数 ID 选择分片，缺少有效身份时拒绝访问。工厂在取模前检查参数和空配置。 | DI 注册、身份切换、非法输入、空配置。未连接实际分库。 |
| Lab 日志与身份 | 分库日志只记录参数个数，避免把 SQL 和实参写入控制台。用户删除和日志创建写 UTC。简化声明读取，旧盐值生成器改用系统加密随机源，保持四字符格式。 | 核对时间种类和现有调用约定。没有迁移历史密码或改变存储格式。 |
| AI | [Qwen 参考图编辑](../../../MS.Microservice.AI/src/MS.Microservice.AI.Qwen/QwenImageReferenceEditClient.cs) 原来接收限制选项却未应用。现在共享编辑字段校验，阻止跨提供方误发，容器注册时经过已有请求管道。 | 在发送前验证限制、模型归属和管道拒绝。保留手工构造入口，未传入管道时仍直接调用提供方。未调用付费模型。 |
| Core | 功能开关使用调用方传入的配置并读取更新。求余先扩大整数范围，覆盖最小负数。默认初始化的 [Validation](../../../src/MS.Microservice.Core/Functional/Validation.cs) 按无错误明细的失败值处理。 | 独立容器、配置重载、整数边界、默认值的比较、哈希、格式化和匹配。 |
| Core 集合 | [RemoveAll](../../../src/MS.Microservice.Core/Extension/ICollectionExtensions.cs) 在列表和链表中按位置或节点删除命中项，避免误删值相等的其他对象。先执行谓词再修改集合。 | 保持顺序、对象身份、谓词抛出时不进行删除。只有 ICollection 接口且没有位置或节点操作的自定义集合仍使用其自身的 Remove 语义。 |
| Excel | [数值导入](../../../src/MS.Microservice.Excel/ExcelHelper.cs) 拒绝超出范围的十进制数和达到 2 的 63 次方的正整数。补齐 NPOI 排除的 SkiaSharp 运行时依赖，避免格式化回退时缺少程序集。 | 新测试在修复前复现溢出及缺失程序集。数值和公式在宽松导入时保持属性初值，在报告模式下逐列报告转换错误。 |

清理了三个空文件或纯注释文件、未注册的内部 ValidateTokenMiddleware、没有调用的私有成员、冗余赋值和引用，以及两份已跟踪的 Python 字节码。Lab 主机保留标准 JWT 认证。移除 6 个闲置中央版本声明后，比对 145 个项目还原文件中的 targets，散列全部相同。补齐 Excel 运行时依赖后，9 个项目的依赖图发生变化，均为 Excel 或其直接、间接消费者。已检查这些项目均解析到 SkiaSharp 4.153.1 的运行时程序集。

## 集合删除测量

Windows、.NET SDK 11.0.101、Release，在同一进程交替执行修改前后的方法。每轮预建 15 个含 0 至 9,999 的列表，经 ICollection 接口删除偶数，核对返回项与保留项顺序及数量。共 7 轮，去掉预热轮后取 6 轮每次调用的中位数。用 GC.GetAllocatedBytesForCurrentThread 统计托管分配。

平均到每次操作的用时从 2.9788 ms 降至 0.1767 ms，分配从 20,128 B 增至 20,192 B。结果只覆盖这一组列表长度和命中比例。复用匹配缓冲区需要额外的池内存，分配数字不代表进程峰值。

## 首轮待确认与保留项

1. **数据库初始化边界**。Lab 的 AuditDemo、SensitiveDataDemo 和 TaskCenterDemo 在启动时为独立 SQLite 示例调用 EnsureCreatedAsync。需决定这些演示是否也由显式迁移工具初始化，调整时须同时提供首次运行入口。[旧种子入口](../../../samples/Lab/MS.Microservice.Lab/Infrastructure/ActivationDbContextSeed.cs) 混用建库和迁移，新建成功时会跳过种子分支，另有全表计数和同步保存。未找到它和旧 MigrateDbContext 的仓库调用，保留公开入口，未执行数据库变更。
2. **用户更新重复查询**。命令和应用服务各自读取用户后，[领域服务](../../../samples/Lab/MS.Microservice.Lab.Domain/Services/UserDomainService.cs) 的 UpdateUserAsync 又按账号读取。合并前要验证并发更新与角色集合跟踪，避免覆盖新状态。
3. **取消与同步等待**。[EitherExtensions](../../../src/MS.Microservice.Core/Functional/EitherExtensions.cs) 和 [ExceptionalExtensions](../../../src/MS.Microservice.Core/Functional/ExceptionalExtensions.cs) 的 TryAsync 会把取消异常转为失败值。CurrentUserResolver 还有同步等待异步结果的入口。更改前需区分依赖现有错误分支的调用方。
4. **疑似闲置的公开样例**。[HighPerformanceBackgroundService](../../../samples/Lab/MS.Microservice.Lab/Application/BackgroundServices/HighPerformanceBackgroundService.cs) 在构造时启动定时器，未观察异步任务异常，也未看到定时器释放。未找到该服务注册。BadPracticeBackgroundService 是反例。UserManager、IShardingAttribute、ThirdSystemEnum 缺少明确生产用途，删除前需确认示例和外部消费者。
5. **发布兼容性**。[API 基线](../../../build/api-baseline.json) 固定在 883b907c 的 net10.0，当前默认目标为 net11.0。[此前 CI 记录](../T-20261214-CODEQL/summary.md) 有 PKV006。未重置基线或取消兼容性检查，需明确旧目标支持期限。

## 首轮验收与间歇性失败

在 Windows 上还原主解决方案，使用 Release 构建。按[此前的本机验证方式](../T-20261214-AUDIT/summary.md)，仅为 Rendering 和 Notifications 测试项目指定 C 盘临时输出，测试宿主使用系统 dotnet。未改变仓库默认路径、超时、跳过条件或断言。

| 检查 | 结果 |
| --- | --- |
| 主解决方案和另 22 个基准或探测项目 | PASS，均为 0 警告、0 错误 |
| 构建布局、事件分派及值对象生成器的消费者验证 | PASS，包括预期的负例诊断 |
| 首轮整解测试，增加最后 3 个用例前 | FAIL，3,962 通过、2 失败、160 跳过 |
| 首轮结束时，52 个测试程序集，MSBuild 并行度 4 | FAIL，3,966 通过、1 失败、160 跳过 |
| 首轮结束时，独立运行完整 Rendering 测试集 | PASS，99 通过、0 失败、6 跳过 |

- **渲染清理**。两轮整解运行均在 [HTML 渲染超时用例](../../../MS.Microservice.Documents/test/MS.Microservice.Documents.Rendering.Tests/HtmlPdfRendererTests.cs) 的 2 秒参数下，同时遇到处理超时和 Chromium 临时数据库文件拒绝访问，实际抛出聚合异常。首次失败后单独运行同组参数 3 轮均通过。最终独立运行完整程序集也通过。文件占用者未确定，保留[现有清理约定](../../../MS.Microservice.Documents/src/MS.Microservice.Documents.Rendering/docs/html-rendering-design.md)，只重试共享或锁冲突。若再现，优先采集失败时的文件句柄和权限信息。
- **任务队列**。首轮 JobExecutorTests 的超时和取消回调测试读取 SQLite 状态时报告磁盘 I/O 错误。单独运行 3 次和第二轮整解均通过。未定位根因，未修改队列逻辑。
- **未覆盖**。跳过项未计入通过数。没有重跑远端 CI、完整容器与外部服务集成、Linux 原生渲染或旧二进制兼容检查。单独复测结果没有替换整解记录。

## 剩余问题处理与最终验收

### T-20261216-CLOSE

- **渲染与任务**。确认已强制终止作业且进程退出后，Windows 拒绝访问错误 5 最多重试三次，每次等待 25 ms，使用原清理预算。正常退出时仍直接报告权限错误。未改变文件权限、只读属性或超时断言。任务测试夹具保持独立 SQLite 连接，避免并发轮询中反复关闭最后一个连接，重启和销毁均释放。未修改生产数据库重试策略。未捕获最初失败瞬间的文件占用者。
- **数据库**。Web 宿主以读写模式连接已有的三个 SQLite 示例库。直接启动前运行 [tool-demos 初始化命令](../../../samples/Lab/MS.Microservice.Lab/README.md)，本地启动脚本在发布后显式执行。手工检查在独立临时目录重复运行两次，审计、任务和敏感数据三个库分别有 4、2、2 张表。将任务库配置到 webroot 的负例被拒绝。旧 MigrateDbContext 仅调用提供的种子委托。开发种子仅在已迁移的空库执行，使用 EF 关系和一次异步保存。旧库不会自动升级。
- **用户修改**。命令和应用服务复用按账号读取的受跟踪用户。角色目录继续执行无跟踪查询，写入前按主键复用已跟踪实例，或附加已有实体。跟踪更新只写变化字段。SQLite 测试确认替换角色不会重复插入角色，其他上下文刚更新的密码不会被覆盖。
- **取消和同步入口**。三个异步包装器透传取消与原令牌。创建用户的角色验证仍按已有业务约定返回 user.roles。旧 CurrentUser 已弃用，容器提供同步投影查询。只使用原两参数构造函数的外部调用者仍需等待异步服务，应迁移到 CurrentUserAsync。
- **后台任务和兼容类型**。定时工作在托管服务执行期串行运行，停止时取消并等待当前工作，异步释放范围。未注册的旧反例、UserManager、IShardingAttribute 和 ThirdSystemEnum 保留原名并标记弃用，未删除外部可能引用的类型。
- **包兼容性**。原 net10.0 基线不能验证 net11.0 包。试验基线 87de0bf 对 Rx 元组改名报 CP0002。采用已包含 Rx 改名的固定版本 3a48c1b，增加独立 Rx 包检查，保留旧 SHA 供追溯。17 个包通过，SDK 自检接受相同和新增 API，拒绝删除成员。未使用诊断豁免。详见[基线与迁移说明](../../components/api-compatibility.md)。

### 验收记录

Windows，SDK 11.0.101，Release，沿用首轮两项测试输出目录设置。修复期间整解一度出现角色跟踪与取消映射两项回归，修正后 45 项 Lab 定向测试通过。最终整解构建 0 警告、0 错误，按并行度 4 运行 52 个测试程序集，TRX 共 4,131 项。其中 3,971 项通过、0 项失败、160 项跳过。独立重复执行 5 项渲染及 1 项队列测试共 3 轮，18 次全部通过。未将重复运行累加到整解统计。未执行远端 CI、生产部署、完整外部服务集成或旧目标框架二进制验证。
