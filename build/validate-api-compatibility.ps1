param(
    [string[]]$Modules,
    [switch]$OriginalBaseline,
    [string]$ReportPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/validation/api-compatibility.json')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
$baseline = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'api-baseline.json') -Raw | ConvertFrom-Json
if ($baseline.formatVersion -ne 2) { throw 'Unexpected API baseline format.' }
if ($OriginalBaseline -and -not $PSBoundParameters.ContainsKey('ReportPath')) {
    $ReportPath = Join-Path $root 'artifacts/validation/api-compatibility-original.json'
}
if (-not $Modules) { $Modules = @($baseline.modules) }
$aiPackages = @(Get-ReleaseModules) -like 'MS.Microservice.AI.*'
foreach ($module in @($Modules) + $aiPackages) {
    if ($module -notin $baseline.modules) { throw "Module is not configured for API protection: $module" }
}

function Export-ApiBaseline([string]$Commit) {
    if ($Commit -cnotmatch '^[a-f0-9]{40}$') { throw 'A full immutable baseline commit SHA is required.' }
    $resolved = & git -C $root rev-parse --verify "$Commit^{commit}"
    if ($LASTEXITCODE -ne 0 -or $resolved -cne $Commit) {
        throw "Baseline commit $Commit is unavailable. Fetch the recorded history; do not replace the baseline automatically."
    }
    $source = Join-Path $working "source-$($Commit.Substring(0, 12))"
    $archive = "$source.zip"
    $moduleDirectories = @(& git -C $root ls-tree --name-only -d $Commit |
        Where-Object { $_.StartsWith('MS.Microservice.', [StringComparison]::Ordinal) })
    if ($LASTEXITCODE -ne 0) { throw "Cannot enumerate modules at $Commit." }
    $paths = @('Directory.Build.props', 'Directory.Build.targets', 'build', '.editorconfig', 'Directory.Packages.props', 'global.json', 'nuget.config', 'src') + $moduleDirectories
    & git -C $root archive --format=zip "--output=$archive" $Commit -- @paths
    if ($LASTEXITCODE -ne 0) { throw "Cannot export baseline $Commit." }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $source)
    $source
}

$currentHead = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the current source revision.' }
$workingTree = @(& git -C $root status --porcelain=v1 --untracked-files=normal)
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the current working-tree state.' }
$working = Join-Path ([IO.Path]::GetTempPath()) ('ms-api-compatibility-' + [Guid]::NewGuid().ToString('N'))
$baselinePackages = Join-Path $working 'baseline-packages'
$currentPackages = Join-Path $working 'current-packages'
$baselineVersion = '1.0.0-api-baseline'
$currentVersion = '1.0.0-api-current.' + [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$results = [Collections.Generic.List[object]]::new()
$report = [ordered]@{
    formatVersion = 2; originalBaseline = [bool]$OriginalBaseline; status = 'running'; baselineCommit = $baseline.commit; currentHead = $currentHead
    currentSource = 'working-tree'; dirty = $workingTree.Count -gt 0; workingTreeStatus = $workingTree
    sdk = (& dotnet --version); modules = $Modules; packages = $results; workingDirectory = $working
}
try {
    New-Item -ItemType Directory $working, $baselinePackages, $currentPackages | Out-Null
    $originalRoot = Export-ApiBaseline $baseline.commit

    # 保留原入口和当前入口的依赖。不能因移除一次项目引用就放弃对旧依赖的检查。
    $originalProjects = @(Get-ModuleProjects $originalRoot $Modules)
    $currentProjects = @(Get-ModuleProjects $root $Modules)
    $protectedModules = @(@($originalProjects + $currentProjects) |
        ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) } | Sort-Object -Unique)

    # 只有审查记录中列出的包采用新契约。同一依赖链中的其他包仍与原基线比较。
    $revisions = @{}
    if (-not $OriginalBaseline) {
        foreach ($change in $baseline.contractChanges) {
            if (-not (Test-Path -LiteralPath (Join-Path $root $change.review) -PathType Leaf)) {
                throw "Missing contract review: $($change.review)"
            }
            foreach ($module in $change.modules) {
                if ($module -notin $baseline.modules) { throw "Unknown contract change: $module" }
                $revisions.Add($module, $change.commit)
            }
        }
    }
    $baselineSdks = @{}
    $groups = $protectedModules | Group-Object { $revisions[$_] ?? $baseline.commit }
    foreach ($group in $groups) {
        $source = if ($group.Name -eq $baseline.commit) { $originalRoot } else { Export-ApiBaseline $group.Name }
        Push-Location $source
        try {
            $baselineSdks[$group.Name] = & dotnet --version
            foreach ($project in Get-ModuleProjects $source $group.Group) {
                $module = [IO.Path]::GetFileNameWithoutExtension($project)
                if ($module -notin $group.Group) { continue }
                # 不同提交可能引用同名但实现不同的项目，不能共享 obj 和 bin。
                Invoke-CheckedDotnet pack $project -c Release --artifacts-path (Join-Path $source 'artifacts') `
                    --output $baselinePackages "-p:PackageVersion=$baselineVersion" --verbosity quiet
            }
        }
        finally { Pop-Location }
    }

    $currentProjects = @(Get-ModuleProjects $root $protectedModules)
    $sourceDirectories = @($currentProjects | ForEach-Object { [IO.Path]::GetRelativePath($root, (Split-Path $_ -Parent)) })
    $report['untrackedSourceFiles'] = @(& git -C $root -c core.quotepath=false ls-files --others --exclude-standard -- @sourceDirectories)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate untracked source inputs.' }

    Push-Location $root
    try {
        foreach ($project in $currentProjects) {
            $module = [IO.Path]::GetFileNameWithoutExtension($project)
            $contract = Join-Path $baselinePackages "$module.$baselineVersion.nupkg"
            if (-not (Test-Path -LiteralPath $contract -PathType Leaf)) { throw "Missing baseline package: $module" }
            $commit = $revisions[$module] ?? $baseline.commit
            Write-Output "Validating API compatibility: $module against $commit"
            $log = Join-Path $working "$module.log"
            $validation = Get-ApiValidationArguments $contract
            # 控制台只显示诊断，独立日志保留每个包的验证过程，包括无警告的成功构建。
            & dotnet pack $project -c Release --artifacts-path (Join-Path $working 'current-artifacts') `
                --output $currentPackages "-p:PackageVersion=$currentVersion" `
                @validation --verbosity quiet "-flp:logfile=$log;verbosity=normal"
            $exitCode = $LASTEXITCODE
            $candidate = Join-Path $currentPackages "$module.$currentVersion.nupkg"
            $hash = if (Test-Path -LiteralPath $candidate -PathType Leaf) { (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash }
            $results.Add([ordered]@{
                module = $module; baselineCommit = $commit; baselineSdk = $baselineSdks[$commit]
                exitCode = $exitCode; log = $log
                result = if ($exitCode -eq 0 -and $hash) { 'passed' } else { 'failed' }
                baselinePackage = $contract; baselineSha256 = (Get-FileHash -LiteralPath $contract -Algorithm SHA256).Hash
                currentPackage = $candidate; currentSha256 = $hash
            })
        }
    }
    finally { Pop-Location }
    $failures = @($results | Where-Object { $_.result -ne 'passed' })
    if ($failures.Count) {
        throw "API compatibility failed for $($failures.module -join ', '). Report: $ReportPath"
    }
    $report.status = 'passed'
    Write-Output "API compatibility passed for $($results.Count) packages. Report: $ReportPath"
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
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportFile
}
