# Agent Harness V1.1 复审修复验收记录

[实施计划](../../agent-harness-v1/v1.1-review-follow-up.md)以 `e2a2c8d` 为基线。使用 Windows、.NET SDK 11.0.101、Release 和 WSL 隔离的 PostgreSQL 16.4。各阶段本机日志和 TRX 保存在 `artifacts/agent-harness-followup/`，重复运行的测试不累加。

## 第一阶段　中断恢复和人工核实

- 修复前，独立进程已落账并退出，禁用发起人后获取核对票据抛出 `UnauthorizedAccessException`。加载资料时撤权的四个核实用例都没有按预期拒绝提交。见 `p1-red-db-trx` 和 `p1-red-trx`。
- 显式迁移专用库两次。修复后四个接管请求仅一次成功，按原键查到一笔效果，批准仍已消费，预算未变。中断时的暂停或取消、迟到回执、错误票据、未确认退出和独立核对人失权均有回归覆盖。加载后拒绝的决定没有写入成功审计。
- `p1a-trx` 中内核 140、数据库 8、示例 55 项通过。补充一项采购人退出后禁用的示例，首次重编译与上一批 testhost 的文件锁冲突。宿主退出后重建，新增用例通过，见 `p1c-trx`。合计 204 项，零跳过。退出事实由可信宿主提供，不能据此承诺自动接管。

## 第二阶段　执行故障与非法提案

- 修复前，期限触发后工具改抛 I/O 异常、授权组件不可用和无法序列化的提案等场景有 11 项失败，见 `p2-red-trx`。修复后两入口都能区分整体截止、调用方取消、工具故障和授权服务故障。脚本、模型和必做步骤均在首次保存前检查提案。把提交结果丢失和回执保存失败分开测，后者保留原键和未决执行，不能凭异常推定写入失败。
- `p2-trx` 内核 156、数据库 8 项通过。示例首次 55/56，`ARevisionUsesOnlyThePermittedFactsAndKeepsOriginalReferences` 在 Windows 的 `LocalRunStore` 替换快照文件时遇到拒绝访问。保留首次结果，未改存储、断言或重试策略。同一 Release 产物单独复跑示例 56/56 通过，见 `p2b-trx`。合计 220 项通过，零跳过。

<!-- followup-evidence -->
