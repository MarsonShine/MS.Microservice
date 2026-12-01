# Root-Cause Bug Fix Protocol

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

Current state: [docs/status.md](docs/status.md). Decisions: [docs/decisions/](docs/decisions/README.md). Remaining work: [docs/framework-optimization-roadmap.md](docs/framework-optimization-roadmap.md). Harness recovery: [docs/harness.md](docs/harness.md).

In a parallel task worktree, resume from its root HANDOFF.md. In the integration checkout, follow the current-state and active-task links. See [session lifecycle](docs/worktree-handoff.md) for closeout and resumption.

When handling a bug, failure, unexpected behavior, or edge case, do not optimize only for the reported example. Treat it as evidence of a potentially broader defect.

## Before editing code

1. Inspect the relevant implementation, call chain, data flow, existing tests, logs, and configuration.
2. Briefly report:
   - Root cause, separating evidence from hypotheses
   - Violated invariant or contract
   - Broader failure class and likely variants
   - Correct fix layer: the lowest appropriate layer that owns the invariant and is shared by affected paths
   - Proposed fix, expected interactions, and regression risks
3. Do not modify code until this analysis is complete.

## Anti-patch rule

Do not add a hardcoded value, special case, or narrow conditional solely to make the reported example pass. A conditional is acceptable only when it represents a genuine business, domain, security, or compatibility rule and has credible regression evidence.

Prefer restoring the violated invariant in shared logic, data models, state transitions, normalization, validation, APIs, or architectural boundaries. Do not over-generalize or refactor unrelated code without evidence.

## Implementation and validation

- Use the smallest sufficient verification for the affected contract; choose cases by root cause and impact, not fixed quotas.
- Reuse existing checks and valid results. Add tests only for concrete regression gaps worth maintaining.
- Preserve explicit testing requirements, established TDD, and required gates; expand checks only for concrete shared or high-risk impact.
- Stop when evidence is sufficient. Revisit the fix layer if related cases fail; disclose unavailable checks without prolonged tooling repair.

## Completion criteria

Complete the fix when the invariant is restored and credible evidence covers the affected behavior and relevant regression risks. Disclose unverified behavior; an unavailable check is not a pass.

Briefly report the root cause, invariant, fix layer, changed behavior, verification performed or reused, and remaining uncertainty.

## C# 控制流排版

新增或修改 C# 控制流时使用 Allman 风格，每层缩进 4 个空格。`if`、`else if`、`else`、`for`、`foreach`、`while` 和 `do` 的语句体始终使用大括号，即使只有一条语句。控制语句头、左右大括号和块内语句分别占行。`else`、`catch` 和 `finally` 从新行开始。`try`、`catch` 和 `finally` 块即使只有一条语句或一行注释，也按多行排版。

## C# 扩展成员

本仓库新增 C# 扩展方法时，统一使用 C# 14 引入的扩展块语法。例如，在静态类中用 `extension(ILogger logger)` 声明接收者，再在块内声明实例扩展方法。同一接收者的相关方法放在同一个块中。修改已有扩展方法时一并迁移该方法的旧式 `this` 首参数声明，保留原有可见性、调用方式和行为。

## Markdown 文档配图

编写或更新文档时，遇到用图更容易说明的数据流、调用顺序、组件关系或数值差异，或需要重画依赖空格、竖线对齐的示意图，使用 `ai-skills:design-document-diagrams`。

流程、时序、状态和组件关系适合自动布局时，直接写 Mermaid。字节偏移、对象所有权或前后对照依赖精确对齐时，由选图技能调用已安装的上游 `diagram-design` 绘制，再将 SVG 放在文档旁，用相对路径和替代文本引用。性能对比用 Vega-Lite 或 Plotly，标明单位和测量条件；目标渲染器需要静态图时保留可编辑图表定义并导出 SVG。

把图放在相关段落、代码或数据旁，用一句话点明读图重点。对照源码核实调用方向、方法名和变量名，对照正文和测量记录核实示例数值与单位。交付前在目标 Markdown 预览中检查实际渲染、标签和箭头。

## Project

- Stack: .NET 11 (`global.json` 11.0.100); PostgreSQL, RabbitMQ, and Keycloak for local runs.
- Build: `dotnet restore --configfile nuget.config`, then `dotnet build --no-restore -c Release`.
- Test: `dotnet test --no-build -c Release`; integration, container, and vulnerability checks are in `.github/workflows/dotnet-ci.yml`.
- Commands: [README](README.md) and [docs/Getting-Started.md](docs/Getting-Started.md) are authoritative; do not copy them here.
- Boundaries: shared modules must not depend on Reference, Lab, or concrete User/Order models; Web is the composition root; schema changes go through the explicit DatabaseMigrator, never startup DDL.
- State: [docs/status.md](docs/status.md); active task: [docs/tasks/active.md](docs/tasks/active.md); harness recovery: [docs/harness.md](docs/harness.md).
