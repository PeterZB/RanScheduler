param(
    [string]$Version = "0.2.2",
    [string]$ApiKey = $env:NUGET_API_KEY,
    [string]$Source = "https://api.nuget.org/v3/index.json",
    [switch]$SkipPack,
    [switch]$SkipDuplicate
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$outputDir = Join-Path (Join-Path $repoRoot "artifacts") "packages"

if ([string]::IsNullOrWhiteSpace($ApiKey)) {
    throw "NuGet API key is required. Pass -ApiKey or set NUGET_API_KEY."
}

Push-Location $repoRoot
try {
    if (-not $SkipPack) {
        New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
        $projects = @(
            "RanScheduler.Core/RanScheduler.Core.csproj",
            "RanScheduler.IJob/RanScheduler.Job.csproj",
            "RanScheduler.SerilogProvider/RanScheduler.SerilogProvider.csproj"
        )
        foreach ($project in $projects) {
            dotnet pack $project -c Release -o $outputDir -p:Version=$Version --nologo
            if ($LASTEXITCODE -ne 0) {
                throw "dotnet pack failed: $project"
            }
        }
    }

    $pushArgs = @("--api-key", $ApiKey, "--source", $Source)
    if ($SkipDuplicate) {
        $pushArgs += "--skip-duplicate"
    }

    foreach ($id in @("RanScheduler.Job", "RanScheduler.Core", "RanScheduler.SerilogProvider")) {
        $package = Join-Path $outputDir "$id.$Version.nupkg"
        if (-not (Test-Path $package)) {
            throw "Package not found: $package"
        }

        dotnet nuget push $package @pushArgs
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet nuget push failed: $id"
        }
    }
}
finally {
    Pop-Location
}
