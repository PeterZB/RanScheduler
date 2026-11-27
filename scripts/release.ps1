# RanScheduler 发布：工作树校验 → CI 门禁 → dotnet pack →（可选）本地打标签。
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File scripts/release.ps1 -Version 0.2.0 [-Tag] [-SkipCi] [-SkipCliTests] [-AllowDirty]
#
# 只做本地动作：不 push 标签、不上传 NuGet。产物在 artifacts/packages/（该目录已被忽略）。
param(
    [string]$Version = "",
    [switch]$Tag,
    [switch]$SkipCi,
    [switch]$SkipCliTests,
    [switch]$AllowDirty
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$outputDir = Join-Path (Join-Path $repoRoot "artifacts") "packages"
$libraries = @(
    "RanScheduler.Core/RanScheduler.Core.csproj",
    "RanScheduler.IJob/RanScheduler.Job.csproj",
    "RanScheduler.SerilogProvider/RanScheduler.SerilogProvider.csproj"
)

# PackageId → nupkg 内必须存在的程序集路径
$expected = [ordered]@{
    "RanScheduler.Core"            = "lib/net8.0/RanScheduler.Core.dll"
    "RanScheduler.Job"             = "lib/net8.0/RanScheduler.Job.dll"
    "RanScheduler.SerilogProvider" = "lib/net8.0/RanScheduler.SerilogProvider.dll"
}

Push-Location $repoRoot
try {
    Write-Host "==> 检查工作树" -ForegroundColor Cyan
    $dirty = @(git status --porcelain)
    if ($dirty.Count -gt 0 -and -not $AllowDirty) {
        throw "工作树不干净（$($dirty.Count) 项）。先提交，或用 -AllowDirty 明确跳过。"
    }
    if ($dirty.Count -gt 0) {
        Write-Host "  -AllowDirty：带着 $($dirty.Count) 项改动打包" -ForegroundColor Yellow
    }

    if (-not $SkipCi) {
        Write-Host "==> CI 门禁" -ForegroundColor Cyan
        & (Join-Path $PSScriptRoot "ci.ps1")
        if ($LASTEXITCODE -ne 0) { throw "CI 失败（退出码 $LASTEXITCODE），不发布。" }
    }

    # 发布前的真机检查：CLI ↔ 引擎的 22 项断言（memory 配置，不依赖 MySQL）。
    # 打包库本身不依赖它，但"rs 能不能用"是发布物的一部分，默认跑。
    if (-not $SkipCliTests) {
        Write-Host "==> CLI ↔ 引擎回归（发布前）" -ForegroundColor Cyan
        & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "test-cli-engine.ps1")
        if ($LASTEXITCODE -ne 0) { throw "CLI 回归失败（退出码 $LASTEXITCODE），不发布。" }
    }

    Write-Host "==> 打包到 $outputDir" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
    Get-ChildItem $outputDir -Filter "*.nupkg" -ErrorAction SilentlyContinue | Remove-Item -Force

    foreach ($project in $libraries) {
        $packArgs = @("pack", $project, "-c", "Release", "-o", $outputDir, "--nologo")
        if ($Version) { $packArgs += "-p:Version=$Version" }
        & dotnet @packArgs
        if ($LASTEXITCODE -ne 0) { throw "打包失败：$project" }
    }

    Write-Host "==> 校验 nupkg 内容" -ForegroundColor Cyan
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    foreach ($id in $expected.Keys) {
        $package = Get-ChildItem $outputDir -Filter "$id.*.nupkg" | Select-Object -First 1
        if (-not $package) { throw "找不到 $id 的 nupkg。" }

        $zip = [System.IO.Compression.ZipFile]::OpenRead($package.FullName)
        try {
            $entry = $zip.Entries | Where-Object { $_.FullName -eq $expected[$id] } | Select-Object -First 1
            if (-not $entry) { throw "$($package.Name) 里没有 $($expected[$id])。" }
            Write-Host ("  {0} -> {1}（{2:N0} 字节）" -f $package.Name, $expected[$id], $package.Length)
        }
        finally {
            $zip.Dispose()
        }
    }

    if ($Tag) {
        if (-not $Version) { throw "-Tag 需要显式 -Version，避免把默认版本当成发布版本。" }
        $tagName = "v$Version"
        if (git tag -l $tagName) { throw "标签 $tagName 已存在。" }
        git tag -a $tagName -m "RanScheduler $Version"
        Write-Host "已创建本地标签 $tagName。推送：" -ForegroundColor Green
        Write-Host "  git push origin $tagName"
    }

    Write-Host "发布产物就绪：$outputDir" -ForegroundColor Green
}
finally {
    Pop-Location
}
