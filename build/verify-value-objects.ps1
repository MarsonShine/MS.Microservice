$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
$working = Join-Path ([IO.Path]::GetTempPath()) ('ms-value-objects-' + [Guid]::NewGuid().ToString('N'))
$generator = Join-Path $PSScriptRoot 'MS.Microservice.ValueObjects.Generator/MS.Microservice.ValueObjects.Generator.csproj'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'consumers/ValueObjects') -Destination $working -Recurse
Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination $working
Copy-Item -LiteralPath (Join-Path $root 'test/MS.Microservice.ValueObjects.Tests/HookProbe.cs') -Destination (Join-Path $working 'Domain')
Invoke-CheckedDotnet pack $generator -c Release --output (Join-Path $working 'feed') --verbosity quiet

Push-Location $working
try {
    # Keep the consumer independent even if TEMP is inside a repository.
    foreach ($file in 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props') {
        '<Project />' | Set-Content -LiteralPath $file
    }
    '<configuration><packageSources><clear/><add key="local" value="feed"/></packageSources></configuration>' |
        Set-Content -LiteralPath nuget.config
    Invoke-CheckedDotnet restore Consumer/Consumer.csproj --configfile nuget.config --packages (Join-Path $working 'packages') --verbosity quiet
    Invoke-CheckedDotnet run --project Consumer/Consumer.csproj -c Release --no-restore --verbosity quiet

    $package = Get-Item -LiteralPath 'feed/MS.Microservice.ValueObjects.Generator.0.1.1.nupkg'
    $zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        $assemblies = @($zip.Entries | Where-Object FullName -like '*.dll')
        if ($assemblies.Count -ne 1 -or $assemblies[0].FullName -ne 'analyzers/dotnet/cs/MS.Microservice.ValueObjects.Generator.dll') {
            throw "Unexpected package assemblies in $package"
        }
    }
    finally { $zip.Dispose() }
    $runtimeCopies = @(Get-ChildItem -LiteralPath 'Consumer/bin/Release/net11.0' -Recurse -Filter 'MS.Microservice.ValueObjects*.dll')
    if ($runtimeCopies.Count -gt 0) {
        throw "Generator assembly copied to runtime output: $runtimeCopies"
    }
    $generated = @(Get-ChildItem -LiteralPath 'Domain/obj' -Filter '*.g.cs' -Recurse)
    foreach ($typeName in 'HookProbe', 'UtcTimeWindow', 'ByteRange') {
        $source = @($generated | Where-Object { Select-String -LiteralPath $_.FullName -Pattern "partial class $typeName\W|partial class @$typeName\W" -Quiet })
        if ($source.Count -ne 1) {
            throw "Expected one generated implementation for $typeName under $working"
        }
        $lines = [IO.File]::ReadAllLines($source[0].FullName).Length
        if ($lines -gt 100) {
            throw "$typeName exceeds the 100-line budget with $lines lines"
        }
        Write-Output "$typeName generated $lines lines."
    }

    Copy-Item -LiteralPath 'ShadowType.cs.txt' -Destination 'Domain/ShadowType.cs'
    Copy-Item -LiteralPath 'InvalidConsumer.cs.txt' -Destination 'Domain/InvalidConsumer.cs'
    $output = @(& dotnet build Domain/Domain.csproj -c Release --no-restore --verbosity quiet 2>&1)
    $exitCode = $LASTEXITCODE
    $diagnostics = @($output | ForEach-Object {
        if ($_ -match 'InvalidConsumer\.cs\((\d+),\d+\).*?\b(VO\d{3})\b') {
            "$($Matches[1]) $($Matches[2])"
        }
    } | Sort-Object -Unique)
    $unexpected = @($output | Where-Object { $_ -match '\b(?:CS|MSB|NU)\d{4}\b' })
    $expected = @(Select-String -LiteralPath 'InvalidConsumer.cs.txt' -Pattern '// (VO\d{3})\s*$' | ForEach-Object {
        "$($_.LineNumber) $($_.Matches[0].Groups[1].Value)"
    } | Sort-Object)
    if ($exitCode -eq 0 -or $unexpected.Count -gt 0 -or $diagnostics.Count -ne $expected.Count -or
        (Compare-Object $expected $diagnostics)) {
        throw "Unexpected constructor or declaration diagnostics in $working. $($output -join [Environment]::NewLine)"
    }
    Write-Output "Packed-consumer diagnostics (line and rule): $($diagnostics -join ', '). Local feed: $working/feed"
}
finally { Pop-Location }
