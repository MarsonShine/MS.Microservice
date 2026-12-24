# P7 切换评审与复测

本页对应 P7 提交，业务基线为 f7d9d2c。项目与命名空间仍沿用 AgentHarness，调用入口、存储结构和运行控制已切换。没有旧循环回退开关。分阶段提交见[验收记录](summary.md)。

## 迁移清单

| 模块 | 已替换的通用机制 | 业务侧继续负责 |
|---|---|---|
| AgentHarness | AgentLoop 和 AgentKernel 已删除。ReadOnlyAgent 与 AgentWorkflowHost 共享 AgentWorkflow，MAF 按条件边选择提案、查询、检查、验收、认领与核对步骤 | AgentRuntime 执行授权后的单次操作。AgentBudget 保留单步限额、费用和发送证据。LoopState 记录尝试与反馈。ProgressTracker 判定重复证据和无进展。RunState 保存执行归属、暂停取消和操作结果 |
| Abstractions | 移除重复工具名称集合，按注册表顺序过滤可见工具。StoredRun 增加工作流版本和检查点 | 身份、能力、工具版本、参数标准化、证据、验收和写入意图。IModelGateway 携带已发送、未发送或未知及计费信息 |
| Adapters | MEAI 的 AIJsonUtilities 从同一个动作 DTO 生成 Schema，严格反序列化取代手写字段读取。沿用 IAIChatProvider 的已解析路由与 MEAI 消息 | 宿主限定动作集合、证据和互斥字段。禁止供应商隐式重试、自动执行工具。LocalRunStore 继续对文件加锁并原子替换 |
| PostgreSql 与 DatabaseMigrator | MAF CheckpointManager 持久化等待消息。RequestPort 接受绑定当前申请的回复，宿主核对结果 | 显式迁移、版本条件更新和事件原子性。执行认领在副作用之前独立提交。外部效果必须有业务回执 |
| QuestionGeneration | MAF 在生成、审查、修复与停止之间选择 | 修复字段、重复题、额度和最终提交 |
| 三个业务宿主与教育图片 | 保修、采购和合同从 Workflow 属性访问新宿主。图片按场景处理，同一时刻每张 Lockstep 图只服务一个批次 | 领域授权、验收、订单核对、图片差异与组内参考图。多批重叠时各自构图，完成后仅缓存一张空闲图 |

脚本和模型提案都经 MAF 的同一条检查路径。存储冲突时只重试同一执行归属下的回执保存，业务工具不在该重试中。工作流定义为 agent-v2/maf-1.29.0。切换时按 [AI README](../../../MS.Microservice.AI/README.md#保存和恢复运行)核清在途业务并使用新运行。旧 API 不提供源码或二进制兼容。没有部署、发布或导入旧运行。

## 机制选择与演练

- 在隔离源码副本将 MAF 和 Workflows 从 1.28.0 升至 1.29.0。两次均执行 AgentFrameworkTests、ModelBoundaryTests、ApprovalTests，分别 92/92。两版均可编译这些调用，不代表全部上游 API 兼容。资产清单中 11 个包更新版本，无新增包名，包括三项 MAF、MEAI 和 Evaluation、Compliance、FileSystemGlobbing、ObjectPool、VectorData、OpenTelemetry.Api 和 Tensors。1.29.0 的 EnableSensitiveData 已废弃，未使用，也没有抑制编译诊断。旧包下载超时后经官方 NuGet 源重试并验签。正式测试项目的 NuGet 传递依赖审计未报告已知漏洞。
- 在隔离副本给 WarrantyDemo 增加 serial 查询，使用 MEAI AIFunctionFactory 和一个 device 参数。通过参数 Schema 检查和 ReadOnlyContract，实际查询一次。为 ContractRules 增加超过 90 天交法务的演练分支，91 天用例无确定答案。两个生产文件和一个测试文件，共 14 项领域边界测试通过，共享库未改。演练规则不发布。普通单参数只读工具使用已有查询契约，无需为每项引入函数包装。结构化读写继续由同一 DTO 验证额外字段、空值和规范顺序。写入不注册为可自动调用的函数。
- AgentFrameworkTests 验证 ChatClientAgent 使用指定 IChatClient，取消不重试。AIContextProvider 在新会话中只注入可见事实，撤权后不带旧凭证。受约束路径仍使用 ModelContext 按当前授权选择证据，避免持久会话历史绕过重新授权。没有开启文件记忆、搜索、技能或自动批准。当前五个场景不需要额外的通用助手、跨服务调度或外部 MCP 服务。
- 主图按监听状态启用 MAF OpenTelemetry。WorkflowTraceCorrelatesModelAndReadWithoutExposingContent 核对同一追踪的模型和查询节点、耗时、两次合成 HTTP 发送和一次查询，未记录测试目标和工具名。调用次数和费用取自业务账本。关闭监听后，PostgreSQL 审计仍能复原审批、操作和回执。格式不支持、瞬时失败、成功消耗一次决策、三次发送。未验证第三方遥测后端。
- P5 后补测发现静态 Lockstep 图在两个批次重叠时拒绝第二个请求。OverlappingBatchesKeepIndependentReferences 先复现，再验证并行批次的参考地址分别为 second 和 first。最终图片 P50 −0.15%，P95 +0.44%，峰值工作集 +19.84%。两版各生成 110 次、编辑 220 次，见 [测量数据](p7-measurements.json) 的 owned。

## 采购性能

使用[采购测试程序](procurement-perf.md)，基线 f7d9d2c，候选使用 Workflow 属性。Windows x64，SDK 11.0.101，Release，预热 3 轮，测量 20 轮，模拟供应商。每轮一笔 480 元订单，一次提交，丢回执后只查原操作，远程模型发送为零。

顺序执行两个完整进程时，基线 P95 在 3.4 至 6.3 秒之间波动。最终两版均在每轮创建工作区之前输出 ready 并用 Console.ReadLine 等待，计时区间不变。每次只允许一个进程执行，轮流交换先后顺序，等待不计入业务延迟。两版使用同一份采购命令行运行时配置。发布命令为 dotnet publish samples/AI/MS.Microservice.Samples.Procurement -c Release -o artifacts/maf/p7-final/cli。将两个测量程序分别发布到 artifacts/maf/p7/paired-base 和 paired-new，执行下方脚本。

| 指标 | 基线 | 候选 | 变化 | 上限 |
|---|---:|---:|---:|---:|
| P50 延迟（ms） | 3012.32 | 3022.46 | +0.34% | +10% |
| P95 延迟（ms） | 3361.38 | 3498.00 | +4.06% | +15% |
| 恢复中位数（ms） | 437.91 | 490.17 | +11.94% | +15% |
| 峰值工作集（MiB） | 74.36 | 87.77 | +18.02% | +20% |

**适用范围**。仅采购 CLI 关闭动态 PGO。共享库不会更改调用进程的设置。默认运行时对照的内存从 79.06 增至 96.16 MiB（+21.63%），不满足 20% 上限。其他长驻宿主需要按自身负载验证后才可切换，不能据此推广 CLI 的配置。

[测量记录](p7-measurements.json)保留各轮结果。concurrent 和 lockstep 为首次对照和主图调度试验。generated、async、events 分别试验生成序列化、异步文件句柄和延迟解析事件，均未采用。reduced、isolated 和 string 为审批图与消息试验。traced 和 paired 为交替测量，static 为仅进程环境关闭动态 PGO，cli 为正式发布配置。images 是未通过的图片并发模式。cliProcesses 为分进程执行 start、approve、run-lost 和 reconcile 的结果。

```python
from pathlib import Path
import subprocess

root = Path("artifacts/maf/p7")
config = "artifacts/maf/p7-final/cli/MS.Microservice.Samples.Procurement.runtimeconfig.json"
apps = {}
for version in ("base", "new"):
    cmd = ["dotnet", "exec", "--runtimeconfig", config, str(root / ("paired-" + version) / "perf.dll")]
    apps[version] = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
    assert apps[version].stdout.readline().strip() == "ready"
for index in range(-3, 20):
    for version in (("base", "new") if index % 2 == 0 else ("new", "base")):
        app = apps[version]
        print("go", file=app.stdin, flush=True)
        line = app.stdout.readline().strip()
        if index < 19:
            assert line == "ready"
        else:
            assert app.wait() == 0
            print(version, line)
```
