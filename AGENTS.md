# MS.Microservice Engineering Guide

<!-- harness:managed v2 sha256:42d3afbf18f5cd42f5eccda2780d359e6e568c3437aaa64259a87b2c2ed8d03f -->
## Working Agreement

- Keep one current task per working tree. Give independent concurrent tasks separate Git worktrees and distinct task IDs; a new chat in the same directory shares that directory's changes.
- Before editing, state the task's in-scope paths, out-of-scope work, and acceptance command.
- A change outside the declared scope is a scope violation: revert it or split it into a new task.
- Done means the acceptance command passed and its output is recorded. Code inspection is not evidence.
- For a parallel task, keep its ID, status and next action in the worktree-root `HANDOFF.md`. Check that tree with `closeout --worktree-task`. Archive its result before retiring the tree.
- The integrator owns `docs/status.md` and `docs/tasks/active.md`; single-task work keeps the existing workflow. A small single-task edit may report its acceptance check without a separate task card.
- Project facts belong in `README.md` and the `## Project` section. Do not copy commands into this block.
- This block is generated. Change the baseline and run `harness sync`; do not edit it by hand.
<!-- /harness:managed -->

## Project Map

Current state: [docs/status.md](docs/status.md). Decisions: [docs/decisions/](docs/decisions/README.md). Remaining work: [docs/framework-optimization-roadmap.md](docs/framework-optimization-roadmap.md). Harness recovery: [docs/harness.md](docs/harness.md).

In a parallel task worktree, resume from its root HANDOFF.md. In the integration checkout, follow the current-state and active-task links. See [session lifecycle](docs/worktree-handoff.md) for closeout and resumption.

## Task Intent and Scope

分析、审查、总结、提案和等待确认的阶段只读，不创建任务卡、不更新状态、不运行自动修复。按用户指定的检查点停下。实现包含范围内的验证。提交、推送、部署、发布或对外发送需要相应授权。只访问必要的数据，输出与记录中隐去敏感信息。

## Outcome and Engineering Judgment

从请求和项目提取目标、约束、范围、证据和退出条件。依据事实判断建议，区分假设与偏好。遇到质疑时核实新证据，说明仍然成立的依据或纠正具体错误。用相同标准比较方案。可以换方法，改变交付目标、缩减范围或降低正确性、安全、兼容性及性能要求前先说明取舍并取得确认。

## Architecture Invariants

- Boundaries: shared modules must not depend on Reference, Lab, or concrete User/Order models; Web is the composition root; schema changes go through the explicit DatabaseMigrator, never startup DDL.
- 保持公共 API 契约。核对源码、二进制和行为兼容性时分别说明证据。

## Implementation

沿用已有模式，按维护成本选择满足完整需求的实现。保持取消、资源释放和失败路径。

### C# 控制流排版

新增或修改 C# 控制流时使用 Allman 风格，每层缩进 4 个空格。`if`、`else if`、`else`、`for`、`foreach`、`while` 和 `do` 的语句体始终使用大括号，即使只有一条语句。控制语句头、左右大括号和块内语句分别占行。`else`、`catch` 和 `finally` 从新行开始。`try`、`catch` 和 `finally` 块即使只有一条语句或一行注释，也按多行排版。

### C# 扩展成员

本仓库新增 C# 扩展方法时，统一使用 C# 14 引入的扩展块语法。例如，在静态类中用 `extension(ILogger logger)` 声明接收者，再在块内声明实例扩展方法。同一接收者的相关方法放在同一个块中。修改已有扩展方法时一并迁移该方法的旧式 `this` 首参数声明，保留原有可见性、调用方式和行为。

## Defect Resolution

修复缺陷、异常和边界问题前，检查相关实现、调用链、数据流、测试、日志和配置。先简述根因证据与假设、被破坏的契约、同类变体、负责该约束的最低适当共享层、拟议修复、交互及回归风险。完成分析后再编辑，说明长度随复杂度调整。

在负责约束的层恢复不变量。禁止用硬编码或特例迎合单个样例。条件分支需体现真实业务、领域、安全或兼容规则，并有可信回归证据。按失败机制选择变体，相关用例仍失败时重新检查修复层级，避免无关重构。仅为值得长期保护的具体缺口增加测试。

## Verification

按行为选择能发现回归的最小充分检查，保留明确测试要求、已有 TDD 和必需门禁。替代检查须在等价条件下证明相同契约。复用结果前确认源码、依赖、配置、产物、运行环境和验收目标仍适用。只补验失效或未覆盖的结论，保留失败输出及原因。

按实际覆盖报告。PASS 表示原条件通过，FAIL 表示验收发现不符合，BLOCKED 表示权限或环境阻止验证，PARTIAL 表示只证明了部分目标。区分产品失败与环境受阻，分别列出未通过的必要项，未运行不能算通过。

## Recovery and Stop Conditions

暂时故障可在预算内重试。确定性失败先改变假设、输入或方法。重复失败且无新证据时停止原尝试，重新评估路径。权限限制和明确禁止的操作不可绕过。技能或依赖缺失时说明影响，继续独立且获授权的部分。证据充分后停止，仍有缺口时明确未完成项及原因。

使用 `dotnet test --no-build` 前核实产物对应当前改动。性能比较保持环境、负载和计量单位可比。完成时简述行为变化、实际验证或复用结果、剩余风险及对初始根因判断的修正。

## Documentation and Skills

审查现有 C# 改动时，优先使用 `ai-skills:csharp-dotnet-code-checklist`。插件不可用时按[仓库审查技能](.github/skills/csharp-dotnet-code-checklist/SKILL.md)执行，脚本和参考资料相对该技能目录解析。一次审查只用一个入口。

当配图能解释数据流、调用、组件关系、数值差异或替代空格对齐图时使用 `ai-skills:design-document-diagrams`。性能对比图使用 Vega-Lite 或 Plotly。目标渲染器需要静态图时，导出 SVG。图放在相关段落旁，说明读图重点。使用相对路径和替代文本，对照源码与测量记录，检查目标 Markdown 预览后再声称渲染正确。

## Project

- Stack: .NET 11 (`global.json` 11.0.100); PostgreSQL, RabbitMQ, and Keycloak for local runs.
- Build: `dotnet restore --configfile nuget.config`, then `dotnet build --no-restore -c Release`.
- Test: `dotnet test --no-build -c Release`; integration, container, and vulnerability checks are in `.github/workflows/dotnet-ci.yml`.
- Commands: [README](README.md) and [docs/Getting-Started.md](docs/Getting-Started.md) are authoritative; do not copy them here.
- State: [docs/status.md](docs/status.md); active task: [docs/tasks/active.md](docs/tasks/active.md); harness recovery: [docs/harness.md](docs/harness.md).
