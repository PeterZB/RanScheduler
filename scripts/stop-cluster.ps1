# RanScheduler 集群停止脚本
# 使用方式: .\scripts\stop-cluster.ps1

param(
    [switch]$Force
)

$ErrorActionPreference = "Continue"

$ColorInfo = "Cyan"
$ColorSuccess = "Green"
$ColorWarning = "Yellow"
$ColorError = "Red"

function Write-Info($message) {
    Write-Host $message -ForegroundColor $ColorInfo
}

function Write-Success($message) {
    Write-Host $message -ForegroundColor $ColorSuccess
}

function Write-Warning($message) {
    Write-Host $message -ForegroundColor $ColorWarning
}

function Write-Error($message) {
    Write-Host $message -ForegroundColor $ColorError
}

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RootDir = Split-Path -Parent $ScriptDir

Set-Location $RootDir

Write-Info "====================================="
Write-Info "  RanScheduler Cluster Stopper"
Write-Info "====================================="
Write-Info ""

$LogDir = "$RootDir\logs"
$Nodes = @("node1", "node2", "node3")
$stoppedCount = 0

foreach ($node in $Nodes) {
    $pidFile = "$LogDir\$node.pid"
    if (-not (Test-Path $pidFile)) {
        Write-Warning "$node PID file not found"
        continue
    }

    $nodePid = (Get-Content $pidFile -Raw).Trim()
    try {
        Stop-Process -Id $nodePid -Force:$Force -ErrorAction Stop
        Write-Success "Stopped $node (PID: $nodePid)"
        $stoppedCount++
    } catch {
        Write-Error "Failed to stop $node (PID: $nodePid): $_"
    }
    Remove-Item $pidFile -ErrorAction SilentlyContinue
}

# 启动脚本可能把口令注入到临时配置里；停集群时一并删掉。
Remove-Item (Join-Path $LogDir 'run-config') -Recurse -Force -ErrorAction SilentlyContinue

# 兜底：按命令行清理仍在运行的引擎。
# 必须用 Get-CimInstance：Get-Process 返回的对象没有可用的 CommandLine，
# 按它过滤恒不成立，会留下仍在运行的引擎却报告"已停止"。
Write-Info ""
Write-Info "Checking for remaining RanScheduler processes..."
$remaining = @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='RanScheduler.Test.exe' OR Name='RanScheduler.Console.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like "*RanScheduler.Console*" })

if ($remaining.Count -gt 0) {
    Write-Warning "Found $($remaining.Count) remaining process(es), cleaning up..."
    foreach ($process in $remaining) {
        Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
    }
}

Write-Info ""
Write-Info "====================================="
Write-Success "  Cluster stopped ($stoppedCount nodes)"
Write-Info "====================================="
