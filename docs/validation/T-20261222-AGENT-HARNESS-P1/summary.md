# Agent Harness 第一阶段验收

2026-12-22，在 `codex/agent-harness-v1-docs` 分支的当前工作区验证，基线为 `058de01`，SDK 为 .NET 11.0.101。保留开始前已存在的[设计计划](../../agent-harness-v1/README.md)和[契约说明](../../agent-harness-v1/contracts-and-acceptance.md)。本次只实现只读循环。

## 行为验收

[库存查询测试](../../../MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.Tests/AgentLoopTests.cs)固定查询目标 `part-42`，由同一份决策脚本按实际返回值选择下一步。下列用例均已通过。

| 验收条件 | 实际结果 |
| --- | --- |
| 同一目标因证据不同而改变路径 | 主查询命中时，2 次决策、1 次查询，返回 12。主查询未命中时，3 次决策、2 次查询，补查后返回 7 |
| 模型不能凭空宣布完成 | 缺少引用、引用空结果、决策步、越界步骤或混入伪造引用时，都没有已验收答案 |
| 引用真实记录仍要核对业务结论 | 把库存 12 错报成 99 时，验收器给出反馈。修正后再次验收，最终返回 12 |
| 允许必要的复查，阻止空转 | 同请求同结果连续出现两次时第 4 步停止。新反馈可触发复查，证据变化可以继续，相同反馈不能无限触发复查 |
| 每次外调前限制步数 | 限额 1、4、5 时实际决策与查询总数分别为 1、4、5。最后一次决策提出的超额查询未执行 |
| 正确结束运行 | 未注册工具未执行。请求帮助、最终拒绝均不返回答案。提前取消、决策后取消和查询期间取消均阻止后续调用 |
| 同一内核多次调用互相隔离 | 第二次运行从空记录和完整步数开始 |

## 复验

从仓库根目录执行以下命令。测试中的观察记录和模拟工具均在进程内创建。

```powershell
dotnet restore MS.Microservice.AI/MS.Microservice.AI.slnx --configfile nuget.config
dotnet build MS.Microservice.AI/MS.Microservice.AI.slnx --no-restore -c Release
dotnet test MS.Microservice.AI/MS.Microservice.AI.slnx --no-build -c Release
dotnet restore MS.Microservice.slnx --configfile nuget.config
dotnet build MS.Microservice.slnx --no-restore -c Release
dotnet test test/MS.Microservice.Architecture.Tests/MS.Microservice.Architecture.Tests.csproj --no-restore -c Release
```

- AI 解决方案 Release 构建 0 警告、0 错误。285 项测试通过，包含新增的 24 项只读循环测试，0 失败、0 跳过。
- 仓库架构测试 46 项通过，0 失败、0 跳过。
- 根解决方案 Release 构建 0 警告、0 错误。根解决方案的测试按影响范围运行了 AI 和架构测试，未执行全仓其他测试。
- 已核对项目和全局 `AGENTS.md` 的中文注释规范一致，项目托管块保持原样。

## 首轮问题与验证边界

沙箱内还原出现 NU1301，测试宿主也无法启动。获准在沙箱外还原依赖、运行测试后成功。初次构建的 IDE0055 排版错误已修正。

最初的 18 项测试中有 4 项失败。两项复现了更换引用和收到新反馈后过早停止的问题，另两项来自工具列表断言使用了错误的比较方式。修正后原 18 项全部通过，新增的 6 项覆盖了重复反馈、混合引用、请求帮助、最终拒绝和取消边界。

本阶段只验证离线编排。只读工具由宿主提供并保证没有业务写入。真实模型、权限策略、网络请求计量、持久化及审批均未接入。
