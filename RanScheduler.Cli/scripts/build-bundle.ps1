# Build a single-file CLI that embeds the self-contained engine.
#   npm run bundle
#   npm run bundle:linux
# Requires: .NET SDK, node/npm, and (on Windows) patch on PATH for pkg (Git usr/bin).
param(
    [ValidateSet('win-x64', 'linux-x64')]
    [string]$Runtime = 'win-x64',
    [string]$Framework = 'net8.0'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$engineName = if ($Runtime -eq 'win-x64') { 'RanScheduler.Test.exe' } else { 'RanScheduler.Test' }
$cliOutput = if ($Runtime -eq 'win-x64') { 'bin/rs.exe' } else { 'bin/rs' }
$pkgScript = if ($Runtime -eq 'win-x64') { 'pkg' } else { 'pkg:linux' }

Push-Location $root
try {
    Write-Host "==> publish engine ($Runtime, $Framework, self-contained, single file)"
    dotnet publish '../RanScheduler.Console/RanScheduler.Test.csproj' -c Release -f $Framework -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o 'artifacts/engine' --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

    Write-Host '==> build CLI bundle'
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "tsup build failed ($LASTEXITCODE)" }

    Write-Host "==> package CLI ($Runtime)"
    npm run $pkgScript
    if ($LASTEXITCODE -ne 0) { throw "pkg failed ($LASTEXITCODE)" }

    Write-Host '==> append engine payload'
    node scripts/append-engine.mjs $cliOutput (Join-Path 'artifacts/engine' $engineName)
    if ($LASTEXITCODE -ne 0) { throw "append failed ($LASTEXITCODE)" }

    Write-Host ('==> done: {0} ({1:N1} MB)' -f $cliOutput, ((Get-Item $cliOutput).Length / 1MB))
}
finally {
    Pop-Location
}
