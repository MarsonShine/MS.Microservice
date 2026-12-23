# Agent Harness V1.1 复审修复验收记录

[实施计划](../../agent-harness-v1/v1.1-review-follow-up.md)以 `e2a2c8d` 为基线。使用 Windows、.NET SDK 11.0.101、Release 和 WSL 隔离的 PostgreSQL 16.4。各阶段本机日志和 TRX 保存在 `artifacts/agent-harness-followup/`，重复运行的测试不累加。

## 第一阶段　中断恢复和人工核实

- 修复前，独立进程已落账并退出，禁用发起人后获取核对票据抛出 `UnauthorizedAccessException`。加载资料时撤权的四个核实用例都没有按预期拒绝提交。见 `p1-red-db-trx` 和 `p1-red-trx`。
- 显式迁移专用库两次。修复后四个接管请求仅一次成功，按原键查到一笔效果，批准仍已消费，预算未变。中断时的暂停或取消、迟到回执、错误票据、未确认退出和独立核对人失权均有回归覆盖。加载后拒绝的决定没有写入成功审计。
- `p1a-trx` 中内核 140、数据库 8、示例 55 项通过。补充一项采购人退出后禁用的示例，首次重编译与上一批 testhost 的文件锁冲突。宿主退出后重建，新增用例通过，见 `p1c-trx`。合计 204 项，零跳过。退出事实由可信宿主提供，不能据此承诺自动接管。

<!-- followup-evidence -->
