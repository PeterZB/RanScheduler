# 故障转移测试脚本
#
# 判定统一交给 test-cluster-regression.ps1 的 failover 动作：只取数据库证据
# （选主任期、台账状态、fencing），不 grep 日志文本。
#
# 原实现按日志文本判定成败：日志跨轮次累积，"became LEADER" 加上当天日期可以命中上一轮的记录，
# 于是故障转移根本没发生也会报成功；节点存活也按 dotnet run 启动器 PID 判断，与引擎本体无关。
#
# 使用方式：
#   .\scripts\test-failover.ps1 -MySqlPassword <pwd>
#   .\scripts\test-failover.ps1 -MySqlPassword <pwd> -KillNode node-01 -KillConfigFile node1.yaml

param(
    [Parameter(Mandatory = $true)][string]$MySqlPassword,
    [string]$KillNode = "node-01",
    [string]$KillConfigFile = "node1.yaml",
    [int]$WaitTime = 90   # 等待新 Leader 接管的秒数（选举超时 30 秒，留足余量）
)

$ErrorActionPreference = "Stop"

$regression = Join-Path $PSScriptRoot "test-cluster-regression.ps1"
if (-not (Test-Path $regression)) {
    Write-Host "找不到 $regression" -ForegroundColor Red
    exit 1
}

& $regression -MySqlPassword $MySqlPassword -Action failover -KillNode $KillNode -KillConfigFile $KillConfigFile -FailoverTimeoutSeconds $WaitTime
exit $LASTEXITCODE
