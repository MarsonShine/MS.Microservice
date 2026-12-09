$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'module-tools.ps1')
$root = Split-Path $PSScriptRoot -Parent
$working = Join-Path ([IO.Path]::GetTempPath()) ('ms-event-dispatch-' + [Guid]::NewGuid().ToString('N'))
$generator = Join-Path $PSScriptRoot 'MS.Microservice.EventDispatch.Generator/MS.Microservice.EventDispatch.Generator.csproj'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'consumers/EventDispatch') -Destination $working -Recurse
Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination $working
Invoke-CheckedDotnet pack $generator -c Release --output (Join-Path $working 'feed') '-p:PackageVersion=1.0.0' --verbosity quiet

Push-Location $working
try {
    '<configuration><packageSources><clear/><add key="local" value="feed"/></packageSources></configuration>' |
        Set-Content -LiteralPath nuget.config
    Invoke-CheckedDotnet restore Consumer/Consumer.csproj --configfile nuget.config --packages (Join-Path $working 'packages') --verbosity quiet
    Invoke-CheckedDotnet run --project Consumer/Consumer.csproj -c Release --no-restore --verbosity quiet

    $events = Get-Content -LiteralPath Family/Events.cs -Raw
    $events.Replace('typeof(Fifth)', 'typeof(Fifth), typeof(Sixth)') | Set-Content -LiteralPath Family/Events.cs
    Invoke-CheckedDotnet build Family/Family.csproj -c Release --no-restore --verbosity quiet
    $output = @(& dotnet build Consumer/Consumer.csproj -c Release --no-restore --verbosity quiet 2>&1)
    $exitCode = $LASTEXITCODE
    $errors = @($output | Where-Object { $_ -match '\b(?:CS|MSB|NU)\d{4}\b' } | Sort-Object -Unique)
    if ($exitCode -eq 0 -or $errors.Count -ne 1 -or $errors[0] -notmatch '\bCS0535\b.*\bProjection\b.*\bApply\(int, (?:[@\w]+\.)*Sixth\)') {
        throw "Expected only CS0535 for Projection missing Apply(int, Sixth) in $working.`n$($output -join [Environment]::NewLine)"
    }
    Write-Output $errors[0]
    Write-Output "Packed generator dispatched five events across assemblies and diagnosed the missing sixth handler. Package feed: $working/feed"
}
finally { Pop-Location }
