param(
    [string[]]$Modules,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Version = '1.0.0-local',
    [string]$RepositoryRoot = (Split-Path $PSScriptRoot -Parent),
    [switch]$GitHubPackages
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = [IO.Path]::GetFullPath($RepositoryRoot)
if (-not $Modules) { $Modules = @(Get-SharedProjects $root | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) }) }
$projects = @(Get-ModuleProjects $root $Modules)
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Package output must be a new directory.' }
New-Item -ItemType Directory $output | Out-Null
$packProperty = if ($GitHubPackages) { '-p:PackForGitHubPackages=true' } else { "-p:PackageVersion=$Version" }
$githubPackageFiles = [ordered]@{}
Push-Location $root
try {
    foreach ($project in $projects) {
        Invoke-CheckedDotnet pack $project -c Release --output $output $packProperty --verbosity quiet
        if ($GitHubPackages) {
            $newPackages = @(Get-ChildItem -LiteralPath $output -Filter '*.nupkg' |
                Where-Object { -not $githubPackageFiles.Contains($_.Name) })
            if ($newPackages.Count -ne 1) {
                throw "Expected one new package for '$project', found $($newPackages.Count). Check that it is packable and its package ID is unique."
            }
            $githubPackageFiles.Add($newPackages[0].Name, $newPackages[0])
        }
    }
}
finally { Pop-Location }
$packageFiles = if ($GitHubPackages) {
    $githubPackageFiles.Values
} else {
    Get-ChildItem -LiteralPath $output -Filter '*.nupkg'
}
$packageFiles | ForEach-Object {
    [ordered]@{ file = $_.Name; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
} | ConvertTo-Json | Set-Content (Join-Path $output 'packages.sha256.json')
Write-Output "Packed $($projects.Count) components into $output"
