$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$migrator = Join-Path $root 'MS.Microservice.AI/src/MS.Microservice.AI.AgentHarness.DatabaseMigrator'
$tests = Join-Path $root 'MS.Microservice.AI/test/MS.Microservice.AI.AgentHarness.PostgreSql.Tests'
$results = Join-Path $root 'artifacts/agent-harness-postgres'
$file = "recovery-$([guid]::NewGuid().ToString('N')).trx"

# 只接受显式指定的测试库，不能把宿主的部署连接当成故障测试的目标。
if ([string]::IsNullOrWhiteSpace($env:AGENT_HARNESS_TEST_POSTGRES)) {
    throw '请设置 AGENT_HARNESS_TEST_POSTGRES，指向本次验收专用的 PostgreSQL 数据库。'
}

$previous = $env:AGENT_HARNESS_POSTGRES
try {
    $env:AGENT_HARNESS_POSTGRES = $env:AGENT_HARNESS_TEST_POSTGRES
    foreach ($attempt in 1..2) {
        dotnet run --project $migrator --no-build -c Release -- migrate
        if ($LASTEXITCODE) { throw "第 $attempt 次迁移失败。" }
    }
}
finally {
    $env:AGENT_HARNESS_POSTGRES = $previous
}

dotnet test $tests --no-build -c Release --logger "trx;LogFileName=$file" --results-directory $results
if ($LASTEXITCODE) { throw 'PostgreSQL 恢复测试执行失败。' }

# 普通 dotnet test 在全部跳过时也可返回 0。只核对本次生成的报告，防止旧结果掩盖漏跑。
[xml]$report = Get-Content -LiteralPath (Join-Path $results $file) -Raw
$summary = $report.TestRun.ResultSummary
$cases = @($report.TestRun.Results.UnitTestResult)
if ($summary.outcome -ne 'Completed' -or $summary.Counters.total -ne $cases.Count -or
    $summary.Counters.passed -ne $cases.Count -or $summary.Counters.executed -ne $cases.Count -or
    $cases.Where({ $_.outcome -ne 'Passed' }).Count) {
    throw 'PostgreSQL 测试结果不完整，或存在未通过的用例。'
}

# 逐项核对关键故障场景，新增用例不能抵消原有场景的缺失。
$required = @(
    'RecoveryTests.WorkflowVersionChangePreventsResumeAfterPause'
    'WriteRecoveryTests.FailedDecisionPreservesCheckpointAndCancellationClearsIt'
    'RecoveryTests.ForcedExitKeepsTheReservedBudget'
    'RecoveryTests.ConcurrentStartsAndClaimsHaveOneWinnerAndLateRepliesCannotReplaceItsSuccessor'
    'RecoveryTests.RejectedEventInsertRollsBackClaimAndLeavesToolUncalled'
    'WriteRecoveryTests.ApprovalAndManualReviewRemainAuditableAfterThePayloadExpires'
    'WriteRecoveryTests.PurgedAuditKeepsOnlyAcceptedReferencesAndTheirOriginalOperation'
    'WriteRecoveryTests.ACallerRollbackCannotEraseTheIntentOfAnExternalWrite'
    'WriteRecoveryTests.CrashBoundariesDoNotRepeatAnExternalEffect'
    'WriteRecoveryTests.PendingApprovalAndLostOrderReceiptSurviveTwoProcessExits'
    'WriteRecoveryTests.DisabledOwnerAfterExternalCommitCanStillBeReconciled'
)
foreach ($name in $required) {
    if ($cases.testName -notcontains "MS.Microservice.AI.AgentHarness.PostgreSql.Tests.$name") {
        throw "缺少 PostgreSQL 测试结果 $name"
    }
}
Write-Host "PostgreSQL 恢复测试通过，共 $($cases.Count) 项。"
