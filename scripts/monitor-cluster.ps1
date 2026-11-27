# RanScheduler Cluster Monitor (滚动模式)
param()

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

$LogDir = "$RootDir\logs"

# Check MySQL availability
$mysqlAvailable = $false
try {
    $null = Get-Command mysql -ErrorAction Stop
    $mysqlAvailable = $true
} catch {}

$mysqlUser = "root"
$mysqlPassword = "your_password"
$mysqlDb = "ran_scheduler_test"

# 记录每个日志文件的最后读取位置
$LastPositions = @{}

Write-Info "====================================="
Write-Info "  RanScheduler Cluster Monitor"
Write-Info "  滚动模式 - 按 Ctrl+C 停止"
Write-Info "====================================="

if (-not $mysqlAvailable) {
    Write-Warning "MySQL client not found in PATH"
    Write-Warning "Database queries will be skipped"
    Write-Info ""
}

# 初始状态检查
Write-Info "--- 初始节点状态 ---"
foreach ($node in @("node1", "node2", "node3")) {
    $pidFile = "$LogDir\$node.pid"
    if (Test-Path $pidFile) {
        $procId = Get-Content $pidFile
        $proc = Get-Process -Id $procId -ErrorAction SilentlyContinue
        if ($proc) {
            Write-Success "  $node`: Running (PID: $procId)"
        } else {
            Write-Error "  $node`: Not running (PID: $procId)"
        }
    } else {
        Write-Warning "  $node`: Not started"
    }
}
Write-Info ""

# 初始化每个日志文件的位置
foreach ($node in @("node1", "node2", "node3")) {
    $logFile = "$LogDir\$node.log"
    if (Test-Path $logFile) {
        $LastPositions[$logFile] = (Get-Item $logFile).Length
    } else {
        $LastPositions[$logFile] = 0
    }
}

Write-Info "--- 开始监控日志输出 ---"
Write-Info ""

# 主循环 - 滚动输出模式
while ($true) {
    # 检查并输出新增日志
    foreach ($node in @("node1", "node2", "node3")) {
        $logFile = "$LogDir\$node.log"
        $pidFile = "$LogDir\$node.pid"

        if (Test-Path $logFile) {
            $fileInfo = Get-Item $logFile
            $currentLength = $fileInfo.Length
            $lastPosition = $LastPositions[$logFile]

            # 如果文件被清空或轮转，重置位置
            if ($currentLength -lt $lastPosition) {
                $LastPositions[$logFile] = 0
                $lastPosition = 0
                Write-Warning "[$node] 日志文件已轮转"
            }

            # 如果有新内容
            if ($currentLength -gt $lastPosition) {
                $stream = [System.IO.File]::Open($logFile, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
                $stream.Position = $lastPosition
                $reader = New-Object System.IO.StreamReader($stream)

                while ($null -ne ($line = $reader.ReadLine())) {
                    if ($line -match "ERR|Error|Failed|Exception") {
                        Write-Host "[$node] $line" -ForegroundColor $ColorError
                    } elseif ($line -match "WRN|Warn") {
                        Write-Host "[$node] $line" -ForegroundColor $ColorWarning
                    } elseif ($line -match "INF.*success|started|running|completed") {
                        Write-Host "[$node] $line" -ForegroundColor $ColorSuccess
                    } else {
                        Write-Host "[$node] $line" -ForegroundColor $ColorInfo
                    }
                }

                $reader.Close()
                $stream.Close()

                $LastPositions[$logFile] = $currentLength
            }
        }
    }

    # 可选：定期输出数据库状态（每30秒）
    if ($mysqlAvailable -and ((Get-Date).Second % 30 -eq 0)) {
        try {
            $leader = & mysql -u $mysqlUser -p$mysqlPassword -D $mysqlDb -e "SELECT leader_node_id FROM cluster_leader_lock;" 2>$null
            if ($leader) {
                $leaderId = $leader | Select-Object -Skip 1
                Write-Info "[DB] Current Leader: $leaderId"
            }
        } catch {
            # 静默处理数据库错误
        }
    }

    Start-Sleep -Milliseconds 500
}
