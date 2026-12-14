[CmdletBinding(DefaultParameterSetName = 'Tag')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Tag')][string]$Tag,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(ParameterSetName = 'Tag')][Nullable[bool]]$Prerelease,
    [Parameter(Mandatory, ParameterSetName = 'GitHubPackages')][switch]$GitHubPackages
)

$ErrorActionPreference = 'Stop'

if (-not $GitHubPackages) {
    # Use one spelling for each NuGet version. Build metadata and case differences do not make a version unique.
    $number = '(?:0|[1-9][0-9]*)'
    $identifier = "(?:$number|[0-9]*[a-z-][0-9a-z-]*)"
    $tagPattern = "\Anuget-v(?<version>$number\.$number\.$number(?<prerelease>-$identifier(?:\.$identifier)*)?)\z"
    if ($Tag -cnotmatch $tagPattern) {
        throw "Invalid NuGet release tag '$Tag'. Use nuget-v1.2.3 or nuget-v1.2.3-rc.1."
    }
    $version = $Matches.version
    $isPrerelease = $Matches.ContainsKey('prerelease')
    if ($null -ne $Prerelease -and $Prerelease -ne $isPrerelease) {
        throw "The GitHub Release prerelease setting must match the version in '$Tag'."
    }
}

$modules = @(
    'MS.Microservice.AI.Abstractions'
    'MS.Microservice.AI.Azure'
    'MS.Microservice.AI.Core'
    'MS.Microservice.AI.DeepSeek'
    'MS.Microservice.AI.OpenAI'
    'MS.Microservice.AI.QuestionGeneration'
    'MS.Microservice.AI.Qwen'
    'MS.Microservice.AspNetCore'
    'MS.Microservice.AspNetCore.Encryption'
    'MS.Microservice.Caching'
    'MS.Microservice.Caching.Redis'
    'MS.Microservice.Core.Reactive'
    'MS.Microservice.EventBus'
    'MS.Microservice.Logging.AspNetCore'
    'MS.Microservice.Logging.Core'
    'MS.Microservice.Logging.NLog'
    'MS.Microservice.Logging.Serilog'
)

if ($GitHubPackages) {
    & (Join-Path $PSScriptRoot 'pack-modules.ps1') -Modules $modules -OutputDirectory $OutputDirectory -GitHubPackages
    return
}

. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
$projects = @(Get-ModuleProjects $root $modules)
& (Join-Path $PSScriptRoot 'pack-modules.ps1') -Modules $modules -OutputDirectory $OutputDirectory -Version $version

$manifestPath = Join-Path $OutputDirectory 'packages.sha256.json'
$packages = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
$packagesByFile = $packages | Group-Object -Property file -AsHashTable -AsString -CaseSensitive
$expectedFiles = @($projects | ForEach-Object { "$([IO.Path]::GetFileNameWithoutExtension($_)).$version.nupkg" })
if ($packagesByFile.Count -ne $expectedFiles.Count) {
    throw "Expected $($expectedFiles.Count) release packages, found $($packagesByFile.Count)."
}
$orderedPackages = @(
    foreach ($file in $expectedFiles) {
        if (-not $packagesByFile.ContainsKey($file)) {
            throw "Missing release package '$file'."
        }
        $packagesByFile[$file][0]
    }
)
# The publisher reads this manifest in dependency order.
ConvertTo-Json -InputObject $orderedPackages | Set-Content -LiteralPath $manifestPath
