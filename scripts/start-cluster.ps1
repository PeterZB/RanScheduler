# RanScheduler 集群启动脚本
# 使用方式: .\scripts\start-cluster.ps1 [-MySqlPassword <pwd>] [-NoSeedDemo] [-Build] [-Clean]
#
# 数据库口令：优先 -MySqlPassword，其次环境变量 RANSCHEDULER_DB_PASSWORD。
# 仓库里的 config/node1-3.yaml 只放占位符；口令会注入到 logs/run-config/ 下的临时配置，
# 不写回仓库文件。两者都没有时会在启动前直接失败。

param(
    [switch]$Build,
    [switch]$Clean,
    [string]$Framework = "net8.0",

    # 数据库口令：参数优先，其次环境变量 RANSCHEDULER_DB_PASSWORD。
    # 仓库里的 config/node1-3.yaml 只保留占位符，真实口令不提交；这里把口令注入到
    # logs\run-config\ 下的临时配置（logs/ 已在 .gitignore 里），原文件名保留，
    # 这样按命令行匹配引擎进程的逻辑（stop-cluster / Resolve-EngineProcessId）不受影响。
    [string]$MySqlPassword = "",

    # 不向引擎传 --seed-demo：需要干净的库做回归时用。
    [switch]$NoSeedDemo
)

$ErrorActionPreference = "Stop"

# 颜色定义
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

# 引擎本体是 dotnet run 的子进程：杀掉启动器不会停掉引擎本体，
# 因此 pid 文件记录的是按命令行解析出来的引擎进程。
function Resolve-EngineProcessId([string]$ConfigFile, [int]$TimeoutSeconds = 30) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $engine = Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='RanScheduler.Test.exe' OR Name='RanScheduler.Console.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -like "*$ConfigFile*" -and $_.CommandLine -notlike "*--project*" } |
            Select-Object -First 1
        if ($engine) { return $engine.ProcessId }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

# 获取脚本所在目录
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RootDir = Split-Path -Parent $ScriptDir

Set-Location $RootDir

Write-Info "====================================="
Write-Info "  RanScheduler Cluster Starter"
Write-Info "====================================="
Write-Info ""

# 创建日志目录
$LogDir = "$RootDir\logs"
if (-not (Test-Path $LogDir)) {
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    Write-Info "Created logs directory"
}

# ── 数据库口令 ──
# config/node*.yaml 里是占位符：口令从参数或环境变量取，取不到就在启动前失败，
# 而不是让三个节点各连一次库、各报一遍 "Access denied"。
$dbPassword = $MySqlPassword
if ([string]::IsNullOrEmpty($dbPassword)) { $dbPassword = $env:RANSCHEDULER_DB_PASSWORD }

if ($dbPassword -and $dbPassword -match '[;\"''\s]') {
    throw "数据库口令不能包含引号、分号或空白字符（会破坏连接串与 YAML）。"
}

function Resolve-NodeConfig([string]$configPath, [string]$password) {
    # 用 .NET IO 读写，不用 Get-Content/Set-Content：Windows PowerShell 5.1 的 -Raw
    # 在这份 UTF-8 配置上会丢换行（实测 31 个 LF 只剩 27 个），把注释和下一行粘成一行，
    # 结果 conn_str 变成注释的一部分、配置校验失败。
    $content = [IO.File]::ReadAllText($configPath, [Text.Encoding]::UTF8)

    if (-not $password) {
        if ($content -match '(?im)Pwd\s*=\s*(your_password|\s*;)') {
            throw "配置文件 $configPath 里的数据库口令还是占位符。请用 -MySqlPassword <pwd> 传入（或设置 RANSCHEDULER_DB_PASSWORD），或在本地把口令填回去——不要把真实口令提交回仓库。"
        }
        return $configPath
    }

    # 只替换 Pwd=/Password= 的值；连接串其余部分与 YAML 其他内容原样保留。
    $updated = [regex]::Replace($content, '(?im)(Pwd|Password)\s*=\s*[^;\"]*', {
        param($match) 'Pwd=' + $password
    })

    $runConfigDir = Join-Path $LogDir 'run-config'
    New-Item -ItemType Directory -Force -Path $runConfigDir | Out-Null
    $target = Join-Path $runConfigDir (Split-Path -Leaf $configPath)
    [IO.File]::WriteAllText($target, $updated, (New-Object Text.UTF8Encoding($false)))
    Write-Info "使用临时配置（含口令，已忽略）：$target"
    return $target
}

$seedArgs = if ($NoSeedDemo) { @() } else { @("--seed-demo") }

# 清理之前的进程和日志
if ($Clean) {
    Write-Warning "Cleaning up previous processes and logs..."
    
    # 停止之前的 RanScheduler 引擎进程。
    # 必须用 Get-CimInstance：Get-Process 返回的对象没有可用的 CommandLine，
    # 按它过滤恒不成立，会留下仍在运行的引擎。
    Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='RanScheduler.Test.exe' OR Name='RanScheduler.Console.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -like "*RanScheduler.Console*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    
    # 清理日志文件
    Remove-Item "$LogDir\*.log" -ErrorAction SilentlyContinue
    Remove-Item "$LogDir\*.pid" -ErrorAction SilentlyContinue
    # 临时配置里有口令，必须一并清掉
    Remove-Item (Join-Path $LogDir 'run-config') -Recurse -Force -ErrorAction SilentlyContinue
    
    Write-Success "Cleanup completed"
    Start-Sleep -Seconds 2
}

# 编译项目
if ($Build) {
    Write-Info "Building solution..."
    dotnet build RanScheduler.sln --configuration Release --framework $Framework
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Build failed!"
        exit 1
    }
    Write-Success "Build completed successfully"
}

# 检查配置文件
Write-Info ""
Write-Info "Checking configuration files..."
$configFiles = @(
    "$RootDir\config\node1.yaml",
    "$RootDir\config\node2.yaml",
    "$RootDir\config\node3.yaml"
)

foreach ($config in $configFiles) {
    if (-not (Test-Path $config)) {
        Write-Error "Configuration file not found: $config"
        exit 1
    }
}
Write-Success "All configuration files found"

# 口令注入与占位符检查放在启动之前：口令问题不该等到 "Step 1" 才暴露。
$node1Config = Resolve-NodeConfig "$RootDir\config\node1.yaml" $dbPassword
$node2Config = Resolve-NodeConfig "$RootDir\config\node2.yaml" $dbPassword
$node3Config = Resolve-NodeConfig "$RootDir\config\node3.yaml" $dbPassword
Write-Success "Configuration files ready"

# 步骤 1: 启动 Node 1 (将成为 Leader)
Write-Info ""
Write-Info "====================================="
Write-Info "  Step 1: Starting Node 1 (Leader)"
Write-Info "====================================="

$node1Log = "$LogDir\node1.log"
$node1Err = "$LogDir\node1.err"

$node1 = Start-Process -FilePath "dotnet" -ArgumentList (@("run", "--project", "RanScheduler.Console", "--framework", $Framework, "--", "--config", $node1Config) + $seedArgs) -RedirectStandardOutput $node1Log -RedirectStandardError $node1Err -PassThru

$node1Pid = Resolve-EngineProcessId $node1Config
if (-not $node1Pid) {
    $node1Pid = $node1.Id
    Write-Warning "未找到 Node 1 的引擎进程，pid 文件退化为启动器 PID"
}
$node1Pid | Out-File "$LogDir\node1.pid"
Write-Success "Node 1 started (PID: $node1Pid) - Port 5001"

# 步骤 2: 等待 Leader 完全就绪
Write-Info ""
Write-Info "Step 2: Waiting for Leader to be ready..."

# 先等待固定时间确保进程启动
Start-Sleep -Seconds 3

# 然后检查日志确认 Leader 角色
$maxWait = 30
$waited = 3
$leaderReady = $false

while ($waited -lt $maxWait) {
    Start-Sleep -Seconds 1
    $waited++
    
    if (Test-Path $node1Log) {
        $logContent = Get-Content $node1Log -Raw -ErrorAction SilentlyContinue
        if ($logContent -like "*became LEADER*") {
            $leaderReady = $true
            break
        }
    }
    
    Write-Progress -Activity "Waiting for Leader" -Status "$waited seconds elapsed" -PercentComplete (($waited / $maxWait) * 100)
}

Write-Progress -Activity "Waiting for Leader" -Completed

if (-not $leaderReady) {
    Write-Warning "Leader may not be ready yet, but continuing..."
} else {
    Write-Success "Leader is ready!"
}

# 额外等待 3-5 秒确保 gRPC 服务器完全启动
Write-Info "Waiting 3 seconds for gRPC server to fully start..."
Start-Sleep -Seconds 3

# 步骤 3: 启动 Node 2 (Worker)
Write-Info ""
Write-Info "====================================="
Write-Info "  Step 3: Starting Node 2 (Worker)"
Write-Info "====================================="

$node2Log = "$LogDir\node2.log"
$node2Err = "$LogDir\node2.err"

$node2 = Start-Process -FilePath "dotnet" -ArgumentList (@("run", "--project", "RanScheduler.Console", "--framework", $Framework, "--", "--config", $node2Config) + $seedArgs) -RedirectStandardOutput $node2Log -RedirectStandardError $node2Err -PassThru

$node2Pid = Resolve-EngineProcessId $node2Config
if (-not $node2Pid) {
    $node2Pid = $node2.Id
    Write-Warning "未找到 Node 2 的引擎进程，pid 文件退化为启动器 PID"
}
$node2Pid | Out-File "$LogDir\node2.pid"
Write-Success "Node 2 started (PID: $node2Pid) - Port 5002"

# 步骤 4: 启动 Node 3 (Worker)
Write-Info ""
Write-Info "====================================="
Write-Info "  Step 4: Starting Node 3 (Worker)"
Write-Info "====================================="

$node3Log = "$LogDir\node3.log"
$node3Err = "$LogDir\node3.err"

$node3 = Start-Process -FilePath "dotnet" -ArgumentList (@("run", "--project", "RanScheduler.Console", "--framework", $Framework, "--", "--config", $node3Config) + $seedArgs) -RedirectStandardOutput $node3Log -RedirectStandardError $node3Err -PassThru

$node3Pid = Resolve-EngineProcessId $node3Config
if (-not $node3Pid) {
    $node3Pid = $node3.Id
    Write-Warning "未找到 Node 3 的引擎进程，pid 文件退化为启动器 PID"
}
$node3Pid | Out-File "$LogDir\node3.pid"
Write-Success "Node 3 started (PID: $node3Pid) - Port 5003"

Write-Info ""
Write-Info "====================================="
Write-Success "  Cluster started successfully!"
Write-Info "====================================="
Write-Info ""
Write-Info "Node Status:"
Write-Info "  - Node 1 (Leader):  PID $node1Pid  Port 5001"
Write-Info "  - Node 2 (Worker):  PID $node2Pid  Port 5002"
Write-Info "  - Node 3 (Worker):  PID $node3Pid  Port 5003"
Write-Info ""
Write-Info "Log Files:"
Write-Info "  - $node1Log"
Write-Info "  - $node2Log"
Write-Info "  - $node3Log"
Write-Info ""
Write-Info "Useful Commands:"
Write-Info "  Get-Content logs\node1.log -Tail 20    # 查看 Node 1 日志"
Write-Info "  .\scripts\stop-cluster.ps1            # 停止集群"
Write-Info "  .\scripts\monitor-cluster.ps1         # 监控集群状态"
Write-Info ""
Write-Warning "Press Ctrl+C to stop viewing this summary (cluster will keep running)"


