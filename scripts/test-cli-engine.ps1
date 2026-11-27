# CLI ↔ 引擎回归：启动 → 状态 → 加任务 → 列表 → 删任务 → 停止。
#
#   powershell -ExecutionPolicy Bypass -File scripts/test-cli-engine.ps1
#   powershell -ExecutionPolicy Bypass -File scripts/test-cli-engine.ps1 -Config node1.yaml
#
# 判定只认 CLI 的退出与输出、pid 文件、以及进程是否清干净。
# Ink 会把整屏重绘写进 stdout，所以每条命令的输出落到临时文件再回读，不当管道用。
#
# 注意：本脚本要求所选配置能在这台机器上跑起来（memory.yaml 不依赖数据库；node1.yaml 之类需要
# 可连的 MySQL 与已建好的库）。跑完会停掉它启动的节点。
param(
    [string]$Config = "memory.yaml",
    [int]$CommandTimeoutSeconds = 180,
    [string]$CliDirectory = "RanScheduler.Cli"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$cliPath = Join-Path $repoRoot "$CliDirectory\dist\cli.js"
$logDir = Join-Path $repoRoot "logs"
$tempDir = Join-Path $env:TEMP ("cli-engine-e2e-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$ansiPattern = "$([char]27)\[[0-9;]*[A-Za-z]"

$assertions = 0
$failures = @()

function Assert-True([bool]$condition, [string]$description, [string]$detail = "") {
    $script:assertions++
    if ($condition) {
        Write-Host "  [PASS] $description"
    }
    else {
        Write-Host "  [FAIL] $description $detail" -ForegroundColor Red
        $script:failures += "$description $detail"
    }
}

# 跑一条 rs 命令，返回去掉 ANSI 控制字符后的输出。
#
# 用直接调用而不是 Start-Process：PowerShell 把数组拼成命令行时会让每一项里的空格裸露出来，
# `0/5 * * * * ?` 这种带空格的取值会被重新切开（引擎收到残缺的 cron，报 "Unexpected end of
# expression"）。直接调用走 PowerShell 的参数绑定，数组里每一项都作为完整参数传给 node。
function Invoke-Rs {
    param([string[]]$Arguments)

    $text = & node $cliPath @Arguments 2>&1 | Out-String
    if ($null -eq $text) { return "" }
    return ($text -replace $ansiPattern, "")
}

function Stop-AnyEngine {
    Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='RanScheduler.Test.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine -match 'RanScheduler' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
}

if (-not (Test-Path $cliPath)) {
    throw "找不到 CLI 构建产物：$cliPath（先 cd $CliDirectory; npm ci; npm run build）"
}

New-Item -ItemType Directory -Force -Path $tempDir | Out-Null # 仅用于放置诊断文件
$nodeId = [IO.Path]::GetFileNameWithoutExtension($Config)
$pidFile = Join-Path $logDir "$nodeId.pid"
$jobName = "cli-e2e-" + [Guid]::NewGuid().ToString("N").Substring(0, 6)
$jobId = ""

Write-Host "== CLI ↔ 引擎回归 =="
Write-Host "CLI： $cliPath"
Write-Host "配置：$Config"
Write-Host ""

try {
    # 干净起点：上一次失败重跑时不要让残留进程干扰判定
    Stop-AnyEngine
    Remove-Item $pidFile -Force -ErrorAction SilentlyContinue

    Write-Host "[1] rs start"
    $started = Invoke-Rs @("start", "--config", $Config)
    Assert-True ($started -match "Engine started successfully") "引擎启动成功" "(实际：$(($started -split "`r?`n" | Where-Object { $_ -match 'Failed|started' }) -join ' '))"
    Assert-True (Test-Path $pidFile) "pid 文件写出：$pidFile"

    Write-Host ""
    Write-Host "[2] rs status"
    $status = Invoke-Rs @("status")
    # 内存/单机模式下引擎报的 node_id 是 "single-node"（DistributedContext.NodeId 为空时的兜底），
    # 与配置文件名推出来的 $nodeId 不一定相同，这里只认"有一行在跑"
    Assert-True ($status -match "Running") "引擎状态是 Running（Admin gRPC 通）"
    Assert-True ($status -notmatch "Offline") "没有把在跑的节点报成 Offline"

    Write-Host ""
    Write-Host "[3] rs task add（内存任务，每 5 秒）"
    $added = Invoke-Rs @("task", "add", "--name", $jobName, "--cron", "0/5 * * * * ?", "--type", "memory")
    Assert-True ($added -match "added") "新增任务成功" "(实际：$(($added -split "`r?`n" | Where-Object { $_ -match 'Failed|added' }) -join ' '))"
    $match = [regex]::Match($added, "Job (\d+)")
    Assert-True $match.Success "响应里带回新的 job id"
    if ($match.Success) { $jobId = $match.Groups[1].Value }

    Write-Host ""
    Write-Host "[4] rs task list"
    $list = Invoke-Rs @("task", "list")
    Assert-True ($list -match [regex]::Escape($jobName)) "清单里有新建的任务" "(实际：$(($list -split "`r?`n" | Where-Object { $_ -match 'job|No nodes|Failed' }) -join ' '))"
    Assert-True ($list -match "Memory") "清单里的类型列是 Memory（请求字段名对得上才会显示，见 grpcClient 的 snake_case 说明）"

    Write-Host ""
    Write-Host "[5] rs trigger（手工触发一次）"
    # 这条命令曾经把 job id 发成 0：请求用了 camelCase 的 jobId，而 proto-loader 配了 keepCase，
    # 字段名必须是 job_id——不存在的键会被静默忽略，服务端读到 0
    $triggered = Invoke-Rs @("trigger", "--job", $jobId)
    Assert-True ($triggered -match [regex]::Escape($jobId)) "响应里是真实的 job id（不是 0）" "(实际：$(($triggered -split "`r?`n" | Where-Object { $_ -match 'initiated|not found|failed' }) -join ' '))"
    Assert-True ($triggered -notmatch "Job 0 ") "没有出现 Job 0"

    Start-Sleep -Seconds 3
    $execLogs = Invoke-Rs @("logs", "--plain", "--seconds", "6")
    Assert-True ($execLogs -match "Execute True|executed at") "引擎日志里有这次执行的记录" "(实际：$(($execLogs -split "`r?`n" | Where-Object { $_ -match 'Execute|executed|not found' } | Select-Object -First 2) -join ' '))"

    Write-Host ""
    Write-Host "[6] rs task rm"
    $removed = Invoke-Rs @("task", "rm", "--id", $jobId)
    Assert-True ($removed -match "removed") "删除成功" "(实际：$(($removed -split "`r?`n" | Where-Object { $_.Trim() -ne '' }) -join ' '))"

    Write-Host ""
    Write-Host "[7] rs stop"
    $stopped = Invoke-Rs @("stop")
    Assert-True ($stopped -match "stopped") "停止成功" "(实际：$(($stopped -split "`r?`n" | Where-Object { $_ -match 'stopped|No nodes|Failed' }) -join ' '))"
    Assert-True (-not (Test-Path $pidFile)) "pid 文件已清掉"

    Start-Sleep -Seconds 2
    $stillRunning = @(
        Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='RanScheduler.Test.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -and $_.CommandLine -match [regex]::Escape($Config) }
    )
    Assert-True ($stillRunning.Count -eq 0) "该配置的引擎进程已全部退出"

    Write-Host ""
    Write-Host "[8] rs restart（配置在 config/ 之外、以绝对路径启动）"
    # 旧实现重启时拼 `<nodeId>.yaml`，只在配置文件恰好叫这个名字、且位于 config/ 或仓库根时
    # 才找得到。这里刻意把配置复制到临时目录，只有"启动时录下真实路径"才可能重起来。
    $restartConfig = Join-Path $tempDir "restart-node.yaml"
    Copy-Item (Join-Path $repoRoot "config\$Config") $restartConfig -Force
    $restartNodeId = "restart-node"
    $restartPidFile = Join-Path $logDir "$restartNodeId.pid"
    Remove-Item $restartPidFile -Force -ErrorAction SilentlyContinue

    $startedRestart = Invoke-Rs @("start", "--config", $restartConfig)
    Assert-True ($startedRestart -match "Engine started successfully") "临时目录里的配置启动成功" "(实际：$(($startedRestart -split "`r?`n" | Where-Object { $_ -match 'started|Failed' }) -join ' '))"
    Assert-True (Test-Path $restartPidFile) "临时节点的 pid 文件写出"
    $pidBefore = if (Test-Path $restartPidFile) { [int]((Get-Content $restartPidFile -Raw).Trim()) } else { 0 }

    $restarted = Invoke-Rs @("restart")
    Assert-True ($restarted -match "started") "不带 --config 的重启成功（用的是录下的真实路径）" "(实际：$(($restarted -split "`r?`n" | Where-Object { $_ -match 'Config|started|Failed' }) -join ' '))"
    Assert-True (Test-Path $restartPidFile) "重启后 pid 文件仍在"
    $pidAfter = if (Test-Path $restartPidFile) { [int]((Get-Content $restartPidFile -Raw).Trim()) } else { 0 }
    Assert-True ($pidAfter -ne $pidBefore -and $pidAfter -ne 0) "重启换成了新进程（$pidBefore -> $pidAfter）"

    $stoppedRestart = Invoke-Rs @("stop", "--node", $restartNodeId)
    Assert-True ($stoppedRestart -match "stopped") "临时节点停止成功" "(实际：$(($stoppedRestart -split "`r?`n" | Where-Object { $_ -match 'stopped|No nodes|not found' }) -join ' '))"
    Assert-True (-not (Test-Path $restartPidFile)) "临时节点的 pid 文件已清掉"
}
finally {
    Stop-AnyEngine
    Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
if ($failures.Count -eq 0) {
    Write-Host "CLI ↔ 引擎回归 通过（$assertions 项断言）" -ForegroundColor Green
    exit 0
}

Write-Host "CLI ↔ 引擎回归 失败：$($failures.Count)/$assertions 项" -ForegroundColor Red
$failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
exit 1
