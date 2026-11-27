# Build a single rs.exe that embeds the self-contained engine.
#   npm run bundle
# Requires: .NET SDK, node/npm, and patch on PATH for pkg (Git usr/bin on Windows).
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    Write-Host '==> publish engine (win-x64, self-contained, single file)'
    dotnet publish '../RanScheduler.Console/RanScheduler.Test.csproj' -c Release -f net8.0 -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o 'artifacts/engine' --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

    Write-Host '==> build CLI bundle'
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "tsup build failed ($LASTEXITCODE)" }

    Write-Host '==> package rs.exe'
    npm run pkg
    if ($LASTEXITCODE -ne 0) { throw "pkg failed ($LASTEXITCODE)" }

    Write-Host '==> append engine payload to rs.exe'
    $exePath = Join-Path $root 'bin/rs.exe'
    $enginePath = Join-Path $root 'artifacts/engine/RanScheduler.Test.exe'
    $length = (Get-Item $enginePath).Length
    $stream = [IO.File]::Open($exePath, 'Append')
    try {
        $input = [IO.File]::OpenRead($enginePath)
        try { $input.CopyTo($stream) } finally { $input.Close() }
        $stream.Write([BitConverter]::GetBytes([int64]$length), 0, 8)
        $stream.Write([Text.Encoding]::ASCII.GetBytes('RSENGINE'), 0, 8)
    }
    finally {
        $stream.Close()
    }

    Write-Host ('==> done: bin/rs.exe ({0:N1} MB)' -f ((Get-Item $exePath).Length / 1MB))
}
finally {
    Pop-Location
}
