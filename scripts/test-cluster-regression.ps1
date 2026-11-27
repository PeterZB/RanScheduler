# RanScheduler 集群回归验证
#
# 与 test-failover.ps1 的区别：判定只以数据库为准（选主任期、台账状态、fencing），
# 不靠 grep 日志文本，也不会假通过；节点的存活状态由数据库心跳判断，不依赖 PID 文件。
#
# 用法：
#   .\scripts\test-cluster-regression.ps1 -MySqlPassword <pwd> -Action verify
#   .\scripts\test-cluster-regression.ps1 -MySqlPassword <pwd> -Action dll
#   .\scripts\test-cluster-regression.ps1 -MySqlPassword <pwd> -Action failover -KillNode node-01 -KillConfigFile node1.yaml
#
# -Action verify    校验稳态不变量（唯一在线 Leader、任期栅栏、台账按 firing 记账）
# -Action dll       校验 Dll 型任务的台账：确实执行过、结果非空、且只落在 AllowedNodes 允许的节点上
# -Action failover  杀掉指定节点后校验新 Leader 以 epoch+1 接管，且旧任期的待处理行被清空
param(
    [string]$MySqlHost = "127.0.0.1",
    [int]$MySqlPort = 3306,
    [string]$MySqlUser = "root",
    [Parameter(Mandatory = $true)][string]$MySqlPassword,
    [string]$Database = "ran",
    [ValidateSet("verify", "dll", "failover")][string]$Action = "verify",
    [string]$KillNode,
    [string]$KillConfigFile,
    [int]$FailoverTimeoutSeconds = 90
)

$ErrorActionPreference = "Stop"

$mysql = (Get-Command mysql -ErrorAction SilentlyContinue).Source
if (-not $mysql) {
    $mysql = Get-ChildItem "C:\Program Files\MySQL","C:\Program Files (x86)\MySQL" -Recurse -Filter "mysql.exe" -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $mysql) { throw "找不到 mysql 客户端，请把 MySQL bin 目录加入 PATH。" }

# 口令走环境变量：既避免 mysql 的明文警告污染 stderr，也不让口令出现在进程命令行里
$env:MYSQL_PWD = $MySqlPassword
$mysqlArgs = @("-h", $MySqlHost, "-P", "$MySqlPort", "-u", $MySqlUser, "-D", $Database, "--default-character-set=utf8mb4")

$failures = New-Object System.Collections.Generic.List[string]
function Assert-True([bool]$condition, [string]$description, [string]$detail = "") {
    if ($condition) {
        Write-Host "  [PASS] $description"
    }
    else {
        Write-Host "  [FAIL] $description $detail" -ForegroundColor Red
        $failures.Add($description)
    }
}

Write-Host "== RanScheduler 集群回归（$Action） =="

if ($Action -eq "failover") {
    if (-not $KillNode) { throw "-Action failover 需要 -KillNode 指定要杀掉的节点（数据库里的 node_id）。" }
    if (-not $KillConfigFile) { throw "-Action failover 需要 -KillConfigFile 指定该节点的配置文件名，用于定位进程。" }

    $leaderRowBefore = (& $mysql @mysqlArgs -N -e "SELECT CONCAT(leader_node_id, ' ', epoch) FROM cluster_leader_lock LIMIT 1;" 2>$null)
    $leaderBefore = ($leaderRowBefore -split '\s+')[0]
    $epochBefore = [int](($leaderRowBefore -split '\s+')[1])
    Write-Host "当前 Leader=$leaderBefore epoch=$epochBefore；准备杀掉 $KillNode（配置 $KillConfigFile）"

    # 按命令行匹配进程：start-cluster.ps1 记录的是 dotnet run 启动器 PID，杀它不会停掉引擎本体
    $victims = @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
        Where-Object { $_.CommandLine -like "*$KillConfigFile*" })
    if ($victims.Count -eq 0) { throw "没有找到以 $KillConfigFile 启动的引擎进程。" }
    foreach ($v in $victims) { Stop-Process -Id $v.ProcessId -Force }
    Write-Host "已停止 $($victims.Count) 个进程"

    $deadline = (Get-Date).AddSeconds($FailoverTimeoutSeconds)
    $newLeader = $null
    $newEpoch = 0
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 3
        $row = (& $mysql @mysqlArgs -N -e "SELECT CONCAT(leader_node_id, ' ', epoch) FROM cluster_leader_lock LIMIT 1;" 2>$null)
        $newLeader = ($row -split '\s+')[0]
        $newEpoch = [int](($row -split '\s+')[1])
        if ($newLeader -and $newLeader -ne $leaderBefore) { break }
    }

    Assert-True ($newLeader -and $newLeader -ne $leaderBefore) "新 Leader 接管" "(当前=$newLeader)"
    Assert-True ($newEpoch -gt $epochBefore) "任期递增（epoch $epochBefore -> $newEpoch）"

    # 旧 Leader 的行必须被判为失联：否则它会在 cluster_nodes 里继续冒充在线 Leader
    Start-Sleep -Seconds 20
    $staleOnline = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM cluster_nodes WHERE node_id='$KillNode' AND status=0;" 2>$null)
    Assert-True ($staleOnline -eq 0) "被杀节点的行不再标记为 Online" "(实际 $staleOnline)"

    # 任期栅栏：旧任期的未完成行不允许继续挂着
    $stalePending = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM job_assignments WHERE epoch < $newEpoch AND status IN (0,1);" 2>$null)
    Assert-True ($stalePending -eq 0) "旧任期的待处理台账行为 0" "(实际 $stalePending)"
}

# Dll 型任务的台账不变量：真的执行过、结果非空、且没有落在 AllowedNodes 之外的节点上
if ($Action -eq "dll") {
    $dllJobs = @(& $mysql @mysqlArgs -N -e "SELECT JobId FROM RanTimeJob WHERE JobSourceType = 1;" 2>$null)
    Assert-True ($dllJobs.Count -gt 0) "库里存在 Dll 型任务" "(实际 $($dllJobs.Count) 个)"

    foreach ($jobId in $dllJobs) {
        $completed = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM job_assignments WHERE job_id = $jobId AND status = 2 AND COALESCE(execution_result,'') <> '';" 2>$null)
        Assert-True ($completed -gt 0) "Job $jobId 有带执行结果的 Completed 台账行" "(实际 $completed)"

        # AllowedNodes 必须在派单时生效：派给不允许的节点会被 Worker 拒绝并算失败
        $violations = [int](& $mysql @mysqlArgs -N -e @"
SELECT COUNT(*) FROM job_assignments a
JOIN RanTimeJob j ON j.JobId = a.job_id
WHERE a.job_id = $jobId
  AND COALESCE(j.AllowedNodes,'') <> ''
  AND FIND_IN_SET(a.node_id, REPLACE(j.AllowedNodes, ' ', '')) = 0;
"@ 2>$null)
        Assert-True ($violations -eq 0) "Job $jobId 的台账没有落在 AllowedNodes 之外的节点上" "(实际 $violations)"
    }
}

# 稳态不变量：所有动作都校验
$leaderRow = (& $mysql @mysqlArgs -N -e "SELECT CONCAT(leader_node_id, ' ', epoch) FROM cluster_leader_lock LIMIT 1;" 2>$null)
$lockedLeader = ($leaderRow -split '\s+')[0]
$currentEpoch = [int](($leaderRow -split '\s+')[1])

$onlineLeaders = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM cluster_nodes WHERE node_id = '$lockedLeader' AND node_role = 1 AND status = 0 AND last_heartbeat > UTC_TIMESTAMP() - INTERVAL 30 SECOND;" 2>$null)
Assert-True ($onlineLeaders -eq 1) "锁持有者是在线的 Leader（$lockedLeader）" "(实际 $onlineLeaders)"

$otherClaimants = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM cluster_nodes WHERE node_id <> '$lockedLeader' AND node_role = 1 AND status = 0 AND last_heartbeat > UTC_TIMESTAMP() - INTERVAL 30 SECOND;" 2>$null)
Assert-True ($otherClaimants -eq 0) "没有其它在线节点自称 Leader" "(实际 $otherClaimants)"

$anomalies = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM (SELECT job_id FROM job_assignments GROUP BY job_id HAVING COUNT(*) <> COUNT(DISTINCT firing_time)) t;" 2>$null)
Assert-True ($anomalies -eq 0) "台账按 firing 记账：没有 Job 出现同一 firing_time 的多行" "(实际 $anomalies)"

$fencedPending = [int](& $mysql @mysqlArgs -N -e "SELECT COUNT(*) FROM job_assignments WHERE epoch < $currentEpoch AND status IN (0,1);" 2>$null)
Assert-True ($fencedPending -eq 0) "任期 $currentEpoch 之外的待处理台账行为 0" "(实际 $fencedPending)"

Write-Host ""
if ($failures.Count -eq 0) {
    Write-Host "回归通过" -ForegroundColor Green
    exit 0
}

Write-Host "回归失败：$($failures.Count) 项" -ForegroundColor Red
$failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
exit 1
