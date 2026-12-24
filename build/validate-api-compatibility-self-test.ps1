param(
    [string]$ReportPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/validation/api-compatibility-self-test.json')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
$working = Join-Path ([IO.Path]::GetTempPath()) ('ms-api-self-test-' + [Guid]::NewGuid().ToString('N'))
$results = [Collections.Generic.List[object]]::new()
$report = [ordered]@{ status = 'running'; sdk = (& dotnet --version); cases = $results; workingDirectory = $working }
try {
    New-Item -ItemType Directory $working | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination $working
    Copy-Item -LiteralPath (Join-Path $root 'nuget.config') -Destination $working
    '<Project />' | Set-Content -LiteralPath (Join-Path $working 'Directory.Build.props')
    [xml]$properties = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
    $framework = $properties.SelectSingleNode('//TargetFramework').InnerText
    $projectText = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>' + $framework +
        '</TargetFramework><PackageId>ApiCompatibilityFixture</PackageId><Version>1.0.0</Version></PropertyGroup></Project>'
    $cases = [ordered]@{
        baseline = 'public class Contract { public void Existing(string value) { } }'
        unchanged = 'public class Contract { public void Existing(string value) { } }'
        additive = 'public class Contract { public void Existing(string value) { } public void Added() { } }'
        removed = 'public class Contract { }'
        renamed = 'public class Contract { public void Existing(string renamed) { } }'
    }
    $expectedErrors = @{ removed = 'CP0002'; renamed = 'CP0017' }
    Push-Location $working
    try {
        foreach ($case in $cases.GetEnumerator()) {
            $directory = Join-Path $working $case.Key
            New-Item -ItemType Directory $directory | Out-Null
            $project = Join-Path $directory 'ApiCompatibilityFixture.csproj'
            $projectText | Set-Content -LiteralPath $project
            $case.Value | Set-Content -LiteralPath (Join-Path $directory 'Contract.cs')
            $arguments = @('pack', $project, '-c', 'Release', '--artifacts-path', (Join-Path $directory 'artifacts'),
                '--output', (Join-Path $directory 'packages'), '--verbosity', 'minimal')
            if ($case.Key -ne 'baseline') {
                $contract = Join-Path $working 'baseline/packages/ApiCompatibilityFixture.1.0.0.nupkg'
                $arguments += Get-ApiValidationArguments $contract
            }
            $output = @(& dotnet @arguments 2>&1 | ForEach-Object { $_.ToString() })
            $exitCode = $LASTEXITCODE
            $log = Join-Path $directory 'pack.log'
            $output | Set-Content -LiteralPath $log
            $expected = $expectedErrors[$case.Key]
            if ($expected) {
                if ($exitCode -eq 0 -or ($output -join "`n") -notmatch "\b$expected\b") {
                    throw "Fixture '$($case.Key)' must fail with $expected; exit=$exitCode. Inspect $log"
                }
            }
            elseif ($exitCode -ne 0) { throw "Fixture '$($case.Key)' failed unexpectedly; exit=$exitCode. Inspect $log" }
            $results.Add([ordered]@{ case = $case.Key; exitCode = $exitCode; result = 'passed'; log = $log })
        }
    }
    finally { Pop-Location }
    $report.status = 'passed'
    Write-Output "API validation self-test passed: unchanged/additive packages accepted; removed member (CP0002) and renamed parameter (CP0017) rejected. Report: $ReportPath"
}
catch {
    $report.status = 'failed'
    $report['failure'] = $_.Exception.Message
    throw
}
finally {
    $report['validatedAtUtc'] = [DateTimeOffset]::UtcNow
    $reportFile = [IO.Path]::GetFullPath($ReportPath)
    New-Item -ItemType Directory -Force (Split-Path $reportFile -Parent) | Out-Null
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportFile
}

# 最后一次打包可能是预期失败的反例。所有断言和报告写入都成功后，向调用方返回自检结果。
exit 0
