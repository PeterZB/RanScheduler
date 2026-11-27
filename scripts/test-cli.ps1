# CLI 测试入口：环境检查 → 依赖（按需）→ 构建 → 单元 / mock-gRPC E2E →（可选）真引擎回归。
#
#   powershell -ExecutionPolicy Bypass -File scripts/test-cli.ps1
#   powershell -ExecutionPolicy Bypass -File scripts/test-cli.ps1 -UnitOnly
#   powershell -ExecutionPolicy Bypass -File scripts/test-cli.ps1 -E2EOnly
#   powershell -ExecutionPolicy Bypass -File scripts/test-cli.ps1 -RealEngine -Config memory.yaml
#
# 参数：
#   -SkipBuild   跳过 npm run build（已经构建过时用；E2E 跑的是 dist/cli.js）
#   -UnitOnly    只跑 test/unit（纯逻辑，不联网、不需要 dotnet）
#   -E2EOnly     只跑 test/e2e（mock Admin gRPC，不需要真引擎）
#   -RealEngine  额外跑 scripts/test-cli-engine.ps1（需要 dotnet 与可用的配置文件）
#   -Config      真引擎回归用的配置，默认 memory.yaml
#
# 每一步打印耗时与 PASS/FAIL，最后汇总；任一步失败以非 0 退出。
# 测试文件本身不在这里维护：单测在 RanScheduler.Cli/test/unit，E2E 在 test/e2e，
# 测试脚本名以 RanScheduler.Cli/package.json 为准（test / test:unit / test:e2e）。
param(
    [switch]$SkipBuild,
    [switch]$UnitOnly,
    [switch]$E2EOnly,
    [switch]$RealEngine,
    [string]$Config = "memory.yaml"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$cliDirectory = Join-Path $repoRoot "RanScheduler.Cli"
$cliPackage = Join-Path $cliDirectory "package.json"
$cliBundle = Join-Path $cliDirectory "dist\cli.js"
$realEngineScript = Join-Path $PSScriptRoot "test-cli-engine.ps1"
$script:steps = @()
$script:failed = $false
$script:totalStarted = Get-Date

# 记录一步的结果，最后统一汇总。Elapsed 用 Stopwatch，避免墙钟被系统时间调整影响。
function Add-StepResult {
    param([string]$Name, [bool]$Passed, [TimeSpan]$Elapsed, [string]$Detail = "")

    $script:steps += [pscustomobject]@{
        Name    = $Name
        Passed  = $Passed
        Elapsed = $Elapsed
        Detail  = $Detail
    }
}

# 跑一步：捕获异常与退出码，打印耗时和 PASS/FAIL。
#
# 失败时只把 $script:failed 置位、不抛出：调用方据此跳过后续步骤，但汇总与"非 0 退出"
# 仍然会执行，和在 CI 里看到的判定一致。
function Invoke-CliStep {
    param([string]$Name, [scriptblock]$Body)

    Write-Host ""
    Write-Host "==> $Name" -ForegroundColor Cyan

    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    # 先清零：步骤体若全是 cmdlet（比如 & $realEngineScript），不会自己更新退出码
    $global:LASTEXITCODE = 0
    $failureText = ""

    try {
        & $Body
        $exitCode = $LASTEXITCODE
        if ($null -eq $exitCode) { $exitCode = 0 }
    }
    catch {
        $exitCode = 1
        $failureText = $_.Exception.Message
    }

    $timer.Stop()
    $seconds = "{0:N1}" -f $timer.Elapsed.TotalSeconds

    if ($exitCode -eq 0 -and $failureText -eq "") {
        Write-Host "  [PASS] $Name（${seconds}s）" -ForegroundColor Green
        Add-StepResult $Name $true $timer.Elapsed
        return
    }

    if ($failureText -eq "") { $failureText = "退出码 $exitCode" }
    Write-Host "  [FAIL] $Name（${seconds}s）：$failureText" -ForegroundColor Red
    Add-StepResult $Name $false $timer.Elapsed $failureText
    $script:failed = $true
}

# 前提检查失败：缺 node/npm、目录或测试文件时不是"测试失败"，直接给出修法并非 0 退出。
function Stop-Precheck {
    param([string]$Message)

    Write-Host ""
    Write-Host "[FAIL] $Message" -ForegroundColor Red
    exit 1
}

if (-not (Test-Path $cliDirectory)) {
    Stop-Precheck "找不到 CLI 目录：$cliDirectory"
}
if (-not (Test-Path $cliPackage)) {
    Stop-Precheck "找不到 $cliPackage"
}
if ($UnitOnly -and $E2EOnly) {
    Stop-Precheck "-UnitOnly 与 -E2EOnly 不能同时使用；要跑全部测试就不加这两个开关"
}

$nodeCommand = Get-Command node -ErrorAction SilentlyContinue
if ($null -eq $nodeCommand) {
    Stop-Precheck "找不到 node。先安装 Node.js >= 22.15（node:test 的 glob 需要 >= 21；单测的 .proto 文本 loader 需要 module.registerHooks，Node >= 22.15）。"
}
$npmCommand = Get-Command npm -ErrorAction SilentlyContinue
if ($null -eq $npmCommand) {
    Stop-Precheck "找不到 npm。Node.js 安装不完整，重装 Node.js >= 22.15。"
}

$nodeVersion = ((& node --version) -join "").Trim()
# --version 形如 v24.19.0；解析失败也按版本不满足处理
if ($nodeVersion -match '^v?(\d+)\.(\d+)') {
    $nodeMajor = [int]$Matches[1]
    $nodeMinor = [int]$Matches[2]
}
else {
    Stop-Precheck "无法识别 node --version 的输出：'$nodeVersion'（需要 Node.js >= 22.15）"
}
# node:test 的 glob 需要 Node >= 21；单测里用 .proto 文本 loader 桥接 tsup 的 `.proto: text` 导入，
# 依赖内置的 module.registerHooks，该 API 要到 Node 22.15 才可用。取两者中更高的门槛。
if ($nodeMajor -lt 22 -or ($nodeMajor -eq 22 -and $nodeMinor -lt 15)) {
    Stop-Precheck "Node.js 版本过低：$nodeVersion。需要 Node.js >= 22.15（node:test 的 glob 需要 >= 21；单测的 .proto 文本 loader 需要 module.registerHooks，Node >= 22.15）。"
}

# -SkipBuild 不检查产物的话，E2E 会在"找不到 dist/cli.js"上失败，报错点离真正原因很远。
if ($SkipBuild -and -not $UnitOnly -and -not (Test-Path $cliBundle)) {
    Stop-Precheck "指定了 -SkipBuild，但找不到构建产物 $cliBundle。先去掉 -SkipBuild（脚本会 npm run build），或手动 npm run build。"
}

if ($RealEngine) {
    if (-not (Test-Path $realEngineScript)) {
        Stop-Precheck "找不到真引擎回归脚本：$realEngineScript"
    }
    if ($null -eq (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Stop-Precheck "指定了 -RealEngine，但找不到 dotnet。真引擎回归需要 .NET SDK。"
    }
    # 配置既可以是 config/ 下的裸文件名，也可以是绝对路径；这里只做"文件在不在"的快检。
    $resolvedConfig = if ([System.IO.Path]::IsPathRooted($Config)) {
        $Config
    }
    else {
        Join-Path (Join-Path $repoRoot "config") $Config
    }
    if (-not (Test-Path $resolvedConfig)) {
        Stop-Precheck "找不到真引擎回归用的配置：$resolvedConfig（-Config 默认 memory.yaml）"
    }
}

$testScriptName = if ($UnitOnly) { "test:unit" } elseif ($E2EOnly) { "test:e2e" } else { "test" }
$testLabel = if ($UnitOnly) { "单元测试" } elseif ($E2EOnly) { "E2E 测试（mock Admin gRPC）" } else { "全部测试（单元 + E2E）" }

$npmVersion = ((& npm --version) -join "").Trim()

Write-Host "== CLI 测试入口 =="
Write-Host "仓库：   $repoRoot"
Write-Host "CLI：    $cliDirectory"
Write-Host "Node：   $nodeVersion（npm $npmVersion）"
Write-Host "测试集： $testLabel"

# npm 需要以 RanScheduler.Cli 为工作目录；Push/Pop 保证调用方的工作目录不被改变。
Push-Location $cliDirectory
try {
    # 依赖缺失才装：CI 里 ci.ps1 已装过，本地开发通常也有 node_modules
    if (-not (Test-Path (Join-Path $cliDirectory "node_modules"))) {
        if (-not $script:failed) {
            Invoke-CliStep "安装 CLI 依赖（npm ci）" { npm ci --no-audit --no-fund }
        }
    }
    else {
        Write-Host ""
        Write-Host "==> 依赖检查：node_modules 已存在，跳过 npm ci" -ForegroundColor DarkGray
    }

    if (-not $script:failed) {
        if ($SkipBuild) {
            Write-Host ""
            Write-Host "==> 跳过构建（-SkipBuild）" -ForegroundColor Yellow
        }
        else {
            Invoke-CliStep "编译 CLI（npm run build）" { npm run build }
        }
    }

    if (-not $script:failed) {
        Invoke-CliStep "运行$testLabel（npm run $testScriptName）" {
            npm run $testScriptName
        }
    }

    # 真引擎回归单独一步：它依赖 dotnet、可用的配置与端口，失败原因和纯测试不同，
    # 汇总里分开列才能一眼看出是哪一层坏了。
    if (-not $script:failed -and $RealEngine) {
        Invoke-CliStep "真引擎回归（test-cli-engine.ps1 -Config $Config）" {
            & $realEngineScript -Config $Config
        }
    }
}
finally {
    Pop-Location
}

Write-Host ""
Write-Host "== 汇总 ==" -ForegroundColor Cyan
foreach ($step in $script:steps) {
    $seconds = "{0:N1}s" -f $step.Elapsed.TotalSeconds
    if ($step.Passed) {
        Write-Host "  [PASS] $($step.Name)（$seconds）" -ForegroundColor Green
    }
    else {
        Write-Host "  [FAIL] $($step.Name)（$seconds）：$($step.Detail)" -ForegroundColor Red
    }
}

$totalSeconds = "{0:N1}" -f ((Get-Date) - $script:totalStarted).TotalSeconds
if ($script:failed) {
    Write-Host "CLI 测试失败（总耗时 ${totalSeconds}s）" -ForegroundColor Red
    exit 1
}

Write-Host "CLI 测试通过（$($script:steps.Count) 步，总耗时 ${totalSeconds}s）" -ForegroundColor Green
exit 0
