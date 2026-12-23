# Agent Harness V1.1 第四阶段与最终验收

[第四阶段计划](../../agent-harness-v1/v1.1-hardening-plan.md#stage-4)要求只用领域规则、工具和宿主接入合同审核。冻结基线为 `519aeef778d3dabe571afd21836481accf59e62d`，候选为加入本记录的提交。前三个阶段的结果分别见[运行安全](../T-20261223-AGENT-HARNESS-V11-P1/summary.md)、[领域契约](../T-20261223-AGENT-HARNESS-V11-P2/summary.md)和[内核与兼容性](../T-20261223-AGENT-HARNESS-V11-P3/summary.md)。

## 合同审核

按[接入指南](../../agent-harness-v1/getting-started.md#合同审核)在独立进程中运行六组离线数据。所有场景使用相同的任务描述。表中请求数指离线模型收到的调用次数，没有网络请求。所有场景的费用、写入次数和待确认的模型请求数均为零。

| 场景 | 查询顺序 | 模型请求 / 工具 | 实际结果 |
| --- | --- | --- | --- |
| `v1` | 主合同、补充协议 | 3 / 2 | 两份材料一致，建议 60 天。 |
| `v2` | 主合同、补充协议、确认函 | 4 / 3 | 45 天与 30 天冲突，按已签署的确认函建议 30 天。 |
| `reverse` | 补充协议、主合同、确认函 | 4 / 3 | 查询顺序变化，引用的原始步号随之改变，建议仍是 30 天。 |
| `revise` | 主合同、补充协议、确认函 | 5 / 3 | 首次建议 31 天，要求修正。引用原步骤改为 30 天后通过，没有重复查询。 |
| `conflict` | 主合同、补充协议、确认函 | 4 / 3 | 确认函给出第三个期限，验收器要求转交法务核实。 |
| `missing` | 主合同、补充协议 | 3 / 2 | 缺少补充协议，模型请求法务补齐。两种移交都返回 `HelpRequested`，没有成功答案。 |

[合同专项测试](../../../test/MS.Microservice.Samples.AgentHarness.Tests/ContractReviewTests.cs)共 21 项。除上述路径外，重点验证了以下约束。

- 替换确认函中的事实后，结论从 30 天变为 45 天。缺少确认函、确认函未签署或证据内容与原件不一致时不能通过。即使天数正确，漏引确认函也会要求修正。
- 合同正文超过 8 万字符，每轮模型输入上限为 4,096 字符。逐轮检查序列化消息和嵌套条款，核对每条事实只有版本、条款编号和天数。未发现合同标识、正文、金额、签署人、内部备注或附注中的指令。受信验收器仍能读取原文和签署状态。
- 首次用夹带指令的条款编号测试，旧校验只要求编号非空，结果错误地通过。改为在合同工具检查归档编号格式后，两种非法编号都返回 `InvalidToolResult`，没有产生证据或触发第二次请求。复现记录为 `p4-reference-red-s.log`。
- 查询金额、签署人或内部备注时实际查询零次。在查询参数中擅自指定版本、调用采购工具、在正确建议中夹带其他字段、重复字段或改用旧版本，均未产生业务写入。
- 重启后，同键更换合同版本或替换同版本内容都被拒绝，版本、预算、模型和工具次数不变。恢复原件后继续原运行，只补查一项，沿用第 2、4 步的证据。

## 独立接入与冻结检查

[合同领域项目](../../../samples/AI/MS.Microservice.Samples.Contracts.Domain/MS.Microservice.Samples.Contracts.Domain.csproj)只引用共享契约。[宿主](../../../samples/AI/MS.Microservice.Samples.Contracts/ContractDemo.cs)装配可信身份、资料、查询和模型，未注册写工具。[12 项领域边界测试](../../../test/MS.Microservice.Samples.AgentHarness.Tests/DomainBoundaryTests.cs)涵盖三个领域的公共只读契约、同身份同请求键下的记录隔离、六种跨领域查询以及程序集引用。采购继续覆盖安全写入、审批、变价和丢回执恢复。

```powershell
git diff --exit-code 519aeef -- MS.Microservice.AI/src MS.Microservice.AI/test MS.Microservice.AI/MS.Microservice.AI.slnx
git ls-files --others --exclude-standard -- MS.Microservice.AI/src MS.Microservice.AI/test
```

两项均无输出。根解决方案只新增两个合同项目。共享代码和 AI 解决方案保持冻结。AI 模块说明和接入指南已同步更新。

## 阶段复验

本机使用 Windows、.NET SDK 11.0.101、Release 和 WSL 中的独立 PostgreSQL 16.4。用仓库 `nuget.config` 还原，显式构建 AI 解决方案，0 警告、0 错误。连续两次迁移专用库，设置测试连接环境变量后执行数据库测试。示例和测试首次构建报告的排版错误已修正。

| 范围 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: |
| 内核和适配器 | 132 | 0 | 0 |
| 真实 PostgreSQL | 7 | 0 | 0 |
| 其他 AI 模块 | 261 | 0 | 0 |
| 三领域示例 | 55 | 0 | 0 |
| 仓库架构 | 46 | 0 | 0 |
| 阶段合计 | 501 | 0 | 0 |

10 份 TRX 中直接覆盖 Harness 的测试共 194 项。合同之外还执行了 8 组客服和 9 条采购命令行流程。报价 490 元需重新审批，510 元或撤权都未提交。丢回执、模拟退出码 86、再启动和原键查证后，实际提交次数和订单数均为 1。发起人离职后，独立核对人仍能查证，未取得订单内容或下单权。

构建布局、已有 17 个包及 4 个 Harness 包的 API 检查通过。原 V1 调用方直接加载新库，4 类历史样本恢复结果与[第三阶段](../T-20261223-AGENT-HARNESS-V11-P3/summary.md)相同。原调用方源码重新编译通过，8 条规范化轨迹与 `4d5c0fb` 一致。

## 全仓 Release 验收

按[仓库已有的 Windows 复验步骤](../T-20261214-AUDIT/summary.md#全解复验)准备一次性 MSBuild 配置。仅将渲染和通知两个测试项目的输出放到系统盘临时目录，由系统 `dotnet` 加载测试宿主。构建和测试使用同一份配置，没有改变仓库默认输出路径、浏览器、超时、断言或跳过条件。

1. `MS.Microservice.slnx` 按 Release 构建，0 警告、0 错误。首轮按 `-m:4` 测试，4,166 项通过、160 项跳过、1 项失败。文档渲染的 `Render_RejectsWorkerBudgetsAndCleansBeforeAnyCallerWrites` 在 `cssPage` 变体下等待进程退出超过 30 秒，得到 `TimeoutException`，原用例预期 `InvalidDataException`。该模块相对 V1 无改动。
2. 不重编译，单独运行这组 6 个变体全部通过。同一批 Release 产物按 `-m:1` 重新运行整个解决方案，渲染项目 99 项通过、6 项原有跳过。未能确定首轮超时的具体系统原因，不据此保证并行运行时一定不会复现。
3. 最终 55 份 TRX 共 4,167 项通过、0 项失败、160 项跳过。按程序集、完整测试名、参数和结果与 V1 的 55 份 TRX 逐项比对，原有 4,085 个通过项和 160 个跳过项全部一致。新增的 82 项全部通过，其中内核和适配器 46 项、数据库 2 项、领域示例 34 项。阶段验收与全仓运行有重叠，不累加计数。

原有 160 项跳过均在 Harness 之外，未将它们计为通过。

| 项目 | 数量 | 需要的配置或资源 |
| --- | ---: | --- |
| Caching.Redis | 1 | 专用 Redis 测试连接 |
| Documents.Rendering | 6 | Windows 上的 LibreOffice 测试路径 |
| Media.Inference | 64 | 本地推理模型、Python 环境或视频处理依赖 |
| Media | 42 | 显式启用 FFmpeg 与 ffprobe 集成测试 |
| Messaging.IntegrationTests | 13 | 显式启用 PostgreSQL 和 RabbitMQ 集成测试 |
| Excel | 19 | 显式启用性能基准测试 |
| Lab | 15 | 原生工具、模型、渲染或视频处理集成环境 |

本机保留 `artifacts/agent-harness-v11/` 下的验收材料。阶段记录在 `p4-trx/`，API 报告为 `api-p4.json`，构建记录为 `full-build.log`。首轮、渲染复查和最终全仓结果依次在 `full-trx/`、`p4-render-check-trx/` 和 `full-serial-trx/`。V1 对照目录是 `artifacts/agent-harness-v1/test-b55a0f8d0e524aa989dfc9226ab8bca2/`。这些产物只在本机保留，不纳入提交。验收后已关闭并清除本次临时 PostgreSQL 实例，删除系统盘上的临时测试输出和配置。

## 适用范围

三个领域验证了现有契约能够支持此次查询、审批写入和多版本材料审核。合同签署状态来自虚构资料，未验证真实签章。受控传输和离线模型测试只覆盖调用契约和编排行为，真实模型质量、生产认证、下游履约和多机接管仍需单独验证。
