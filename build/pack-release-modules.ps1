[CmdletBinding(DefaultParameterSetName = 'Tag')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Tag')][string]$Tag,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(ParameterSetName = 'Tag')][Nullable[bool]]$Prerelease,
    [Parameter(Mandatory, ParameterSetName = 'GitHubPackages')][switch]$GitHubPackages
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
[xml]$properties = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
$aiVersion = [version]$properties.SelectSingleNode('//AIChatVersionPrefix').InnerText

if (-not $GitHubPackages) {
    # Use one spelling for each NuGet version. Build metadata and case differences do not make a version unique.
    $number = '(?:0|[1-9][0-9]*)'
    $identifier = "(?:$number|[0-9]*[a-z-][0-9a-z-]*)"
    $tagPattern = "\Anuget-v(?<version>$number\.$number\.$number(?<prerelease>-$identifier(?:\.$identifier)*)?)\z"
    if ($Tag -cnotmatch $tagPattern) {
        throw "Invalid NuGet release tag '$Tag'. Use nuget-v1.2.3 or nuget-v1.2.3-rc.1."
    }
    $version = $Matches.version
    # 标签会覆盖所有项目版本，不能把 MEAI 契约发布到旧主版本。
    if (([version]$version.Split('-')[0]).Major -lt $aiVersion.Major) {
        throw "The AI packages require a release tag with major version $($aiVersion.Major) or higher."
    }
    $isPrerelease = $Matches.ContainsKey('prerelease')
    if ($null -ne $Prerelease -and $Prerelease -ne $isPrerelease) {
        throw "The GitHub Release prerelease setting must match the version in '$Tag'."
    }
}

$modules = @(Get-ReleaseModules)

if ($GitHubPackages) {
    & (Join-Path $PSScriptRoot 'pack-modules.ps1') -Modules $modules -OutputDirectory $OutputDirectory -GitHubPackages
    foreach ($module in $modules -like 'MS.Microservice.AI.*') {
        if (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory "$module.$aiVersion.nupkg") -PathType Leaf)) {
            throw "Expected $module at the shared AI package version $aiVersion."
        }
    }
    return
}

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
