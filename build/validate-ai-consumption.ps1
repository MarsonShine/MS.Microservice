param(
    [Parameter(Mandatory)][string]$PackageDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
$feed = (Resolve-Path -LiteralPath $PackageDirectory).Path
$manifest = Get-Content -Raw -LiteralPath (Join-Path $feed 'packages.sha256.json') | ConvertFrom-Json
$modules = @(Get-ReleaseModules) -like 'MS.Microservice.AI.*'
$session = Join-Path ([IO.Path]::GetTempPath()) ('ms-ai-consumer-' + [guid]::NewGuid().ToString('N'))
$work = Join-Path $session 'host'
New-Item -ItemType Directory $work | Out-Null
Write-Output "Consumer directory: $work"
Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination $work
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'consumers/AIConsumer.cs') -Destination $work

# 锁定同一批产物。Threading 由 Core 传递引入，宿主不直接引用它。
$packages = @{}
$aiVersion = $null
$references = foreach ($id in $modules + 'MS.Microservice.Threading') {
    $entries = @($manifest | Where-Object { $_.file -like "$id.*.nupkg" })
    if ($entries.Count -ne 1) { throw "Expected one release package for $id." }
    $path = Join-Path $feed $entries[0].file
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entries[0].sha256) {
        throw "Release checksum mismatch: $id"
    }
    $packages[$id] = $path
    if ($id -in $modules) {
        $version = [IO.Path]::GetFileNameWithoutExtension($path).Substring($id.Length + 1)
        if ($aiVersion -and $version -ne $aiVersion) { throw "Mixed AI package versions: $id $version and $aiVersion." }
        $aiVersion = $version
        '<PackageReference Include="' + $id + '" Version="[' + $version + ']" />'
    }
}
[xml]$props = Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props')
$framework = $props.SelectSingleNode('//TargetFramework').InnerText
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$framework</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    $($references -join "`n    ")
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath "$work/Consumer.csproj"

# 新缓存阻止复用同版本旧包。仓库包只能从指定目录解析。
[xml]$config = Get-Content -Raw -LiteralPath (Join-Path $root 'nuget.config')
$source = $config.CreateElement('add')
$source.SetAttribute('key', 'local')
$source.SetAttribute('value', $feed)
[void]$config.configuration.packageSources.AppendChild($source)
$mapping = $config.CreateElement('packageSourceMapping')
$mapping.InnerXml = '<packageSource key="local"><package pattern="MS.Microservice.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>'
[void]$config.configuration.AppendChild($mapping)
$config.Save("$work/nuget.config")

# 同一宿主安装了四个 Provider。必须从每个包分别沿依赖关系检查，不能只查输出目录。
function Test-SdkReferences([string]$AssetsPath) {
    $assets = Get-Content -Raw -LiteralPath $AssetsPath | ConvertFrom-Json -AsHashtable
    $graph = @{}
    foreach ($entry in $assets.targets[$framework].GetEnumerator()) {
        if ($entry.Value.type -ne 'package') { throw "Unexpected project reference: $($entry.Key)" }
        $graph[$entry.Key.Split('/')[0]] = $entry.Value['dependencies']
    }
    foreach ($id in $modules) {
        $pending = [Collections.Generic.Stack[string]]::new()
        $pending.Push($id)
        $seen = @{}
        while ($pending.Count) {
            $name = $pending.Pop()
            if ($seen[$name]) { continue }
            $seen[$name] = $true
            if ($graph[$name]) {
                foreach ($dependency in $graph[$name].Keys) { $pending.Push($dependency) }
            }
        }
        $provider = $id.Split('.')[-1] -in 'OpenAI', 'Azure', 'DeepSeek', 'Qwen'
        foreach ($sdk in 'OpenAI', 'Microsoft.Extensions.AI.OpenAI') {
            if ($seen.ContainsKey($sdk) -ne $provider) { throw "Unexpected dependency graph for $id and $sdk." }
        }
    }
}

Push-Location $work
try {
    Invoke-CheckedDotnet restore Consumer.csproj --configfile nuget.config --packages "$session/packages"
    Test-SdkReferences 'obj/project.assets.json'
    Invoke-CheckedDotnet build Consumer.csproj -c Release --no-restore
    $output = "$work/bin/Release/$framework"
    foreach ($id in $packages.Keys) {
        $archive = [IO.Compression.ZipFile]::OpenRead($packages[$id])
        try {
            $entry = $archive.GetEntry("lib/$framework/$id.dll")
            if (!$entry) { throw "Missing lib/$framework/$id.dll in release package." }
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath "$output/$id.dll" -Algorithm SHA256).Hash) {
                throw "Consumer output contains a different build of $id."
            }
        }
        finally { $archive.Dispose() }
    }
    Invoke-CheckedDotnet "$output/Consumer.dll"
}
finally { Pop-Location }
