# RanScheduler Cluster Diagnostics
# Collects detailed crash diagnostic information

param(
    [switch]$Continuous,
    [int]$Interval = 10
)

$ColorInfo = "Cyan"
$ColorSuccess = "Green"
$ColorWarning = "Yellow"
$ColorError = "Red"

function Write-Info($message) { Write-Host $message -ForegroundColor $ColorInfo }
function Write-Success($message) { Write-Host $message -ForegroundColor $ColorSuccess }
function Write-Warning($message) { Write-Host $message -ForegroundColor $ColorWarning }
function Write-Error($message) { Write-Host $message -ForegroundColor $ColorError }

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RootDir = Split-Path -Parent $ScriptDir
$LogDir = "$RootDir\logs"
$DiagDir = "$LogDir\diagnostics"

# Create diagnostics directory
if (-not (Test-Path $DiagDir)) {
    New-Item -ItemType Directory -Force -Path $DiagDir | Out-Null
}

$Timestamp = Get-Date -Format "yyyyMMdd_HHmmss"
$ReportFile = "$DiagDir\diagnostic_report_$Timestamp.txt"

function Collect-ProcessInfo {
    $report = @()
    $report += "=== Process Status ==="
    $report += "Timestamp: $(Get-Date)"
    $report += ""
    
    foreach ($node in @("node1", "node2", "node3")) {
        $pidFile = "$LogDir\$node.pid"
        if (Test-Path $pidFile) {
            $procId = Get-Content $pidFile
            $proc = Get-Process -Id $procId -ErrorAction SilentlyContinue
            if ($proc) {
                $report += "$node`: Running (PID: $procId)"
                $report += "  CPU: $($proc.CPU) seconds"
                $report += "  Memory: $([math]::Round($proc.WorkingSet64 / 1MB, 2)) MB"
                $report += "  StartTime: $($proc.StartTime)"
                $report += "  Threads: $($proc.Threads.Count)"
            } else {
                $report += "$node`: NOT RUNNING (PID: $procId) - PROCESS DIED!"
                $report += "  Process crashed or was killed!"
            }
        } else {
            $report += "$node`: No PID file found"
        }
        $report += ""
    }
    
    return $report
}

function Collect-LogErrors {
    $report = @()
    $report += "=== Recent Errors & Exceptions ==="
    $report += "Timestamp: $(Get-Date)"
    $report += ""
    
    foreach ($node in @("node1", "node2", "node3")) {
        $logFile = "$LogDir\$node.log"
        $errFile = "$LogDir\$node.err"
        
        $report += "--- $node ---"
        
        # Check stderr output
        if (Test-Path $errFile) {
            $errContent = Get-Content $errFile -Raw -ErrorAction SilentlyContinue
            if ($errContent) {
                $report += "STDERR:"
                $report += $errContent
            }
        }
        
        # Check log for errors
        if (Test-Path $logFile) {
            $errors = Select-String -Path $logFile -Pattern "ERR|Error|Exception|FATAL|crash" -Context 2,2 | Select-Object -Last 10
            if ($errors) {
                $report += "Recent Errors:"
                $errors | ForEach-Object { 
                    $report += $_.Line
                    if ($_.Context.PreContext) { $report += "  Before: $($_.Context.PreContext -join ', ')" }
                    if ($_.Context.PostContext) { $report += "  After: $($_.Context.PostContext -join ', ')" }
                }
            } else {
                $report += "No errors found in log"
            }
        }
        $report += ""
    }
    
    return $report
}

function Collect-DatabaseInfo {
    $report = @()
    $report += "=== Database Status ==="
    $report += "Timestamp: $(Get-Date)"
    $report += ""
    
    # Try to use mysql client
    $mysqlUser = "root"
    $mysqlPassword = "your_password"
    $mysqlDb = "ran_scheduler_test"
    
    try {
        $leader = & mysql -u $mysqlUser -p$mysqlPassword -D $mysqlDb -e "SELECT * FROM cluster_leader_lock;" 2>$null
        if ($leader) {
            $report += "Leader Lock:"
            $report += $leader
        }
        $report += ""
        
        $nodes = & mysql -u $mysqlUser -p$mysqlPassword -D $mysqlDb -e "SELECT node_id, node_role, status, last_heartbeat FROM cluster_nodes ORDER BY last_heartbeat DESC;" 2>$null
        if ($nodes) {
            $report += "Cluster Nodes:"
            $report += $nodes
        }
        $report += ""
        
        $jobs = & mysql -u $mysqlUser -p$mysqlPassword -D $mysqlDb -e "SELECT COUNT(*) as job_count FROM ran_timejob;" 2>$null
        if ($jobs) {
            $report += "Job Count:"
            $report += $jobs
        }
    } catch {
        $report += "Failed to query database: $_"
    }
    
    return $report
}

function Collect-SystemResources {
    $report = @()
    $report += "=== System Resources ==="
    $report += "Timestamp: $(Get-Date)"
    $report += ""
    
    # Get memory usage
    $memory = Get-WmiObject -Class Win32_OperatingSystem
    $totalMemory = [math]::Round($memory.TotalVisibleMemorySize / 1MB, 2)
    $freeMemory = [math]::Round($memory.FreePhysicalMemory / 1MB, 2)
    $usedMemory = $totalMemory - $freeMemory
    $memoryPercent = [math]::Round(($usedMemory / $totalMemory) * 100, 2)
    
    $report += "Memory:"
    $report += "  Total: $totalMemory MB"
    $report += "  Free: $freeMemory MB"
    $report += "  Used: $usedMemory MB ($memoryPercent%)"
    $report += ""
    
    # Get CPU usage
    $cpu = Get-WmiObject -Class Win32_Processor | Measure-Object -Property LoadPercentage -Average | Select-Object -ExpandProperty Average
    $report += "CPU Average Load: $cpu%"
    $report += ""
    
    # Get disk space
    $disk = Get-WmiObject -Class Win32_LogicalDisk -Filter "DeviceID='C:'"
    $freeDisk = [math]::Round($disk.FreeSpace / 1GB, 2)
    $totalDisk = [math]::Round($disk.Size / 1GB, 2)
    $diskPercent = [math]::Round((($totalDisk - $freeDisk) / $totalDisk) * 100, 2)
    
    $report += "Disk (C:):"
    $report += "  Total: $totalDisk GB"
    $report += "  Free: $freeDisk GB"
    $report += "  Used: $diskPercent%"
    $report += ""
    
    return $report
}

# Main diagnostic logic
Write-Info "====================================="
Write-Info "  RanScheduler Diagnostics"
Write-Info "====================================="
Write-Info ""

if ($Continuous) {
    Write-Info "Continuous monitoring mode (interval: $Interval seconds)"
    Write-Info "Press Ctrl+C to stop"
    Write-Info ""
}

$Iteration = 0
do {
    $Iteration++
    $Report = @()
    
    $Report += "======================================"
    $Report += "Diagnostic Report #$Iteration"
    $Report += "Time: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
    $Report += "======================================"
    $Report += ""
    
    $Report += Collect-ProcessInfo
    $Report += ""
    $Report += Collect-LogErrors
    $Report += ""
    $Report += Collect-DatabaseInfo
    $Report += ""
    $Report += Collect-SystemResources
    
    $ReportText = $Report -join "`r`n"
    
    # Output to console
    Clear-Host
    Write-Host $ReportText
    
    # Save to file
    $ReportText | Out-File -FilePath $ReportFile -Append
    
    # Check for crashed processes
    $crashedNodes = @()
    foreach ($node in @("node1", "node2", "node3")) {
        $pidFile = "$LogDir\$node.pid"
        if (Test-Path $pidFile) {
            $procId = Get-Content $pidFile
            $proc = Get-Process -Id $procId -ErrorAction SilentlyContinue
            if (-not $proc) {
                $crashedNodes += $node
            }
        }
    }
    
    if ($crashedNodes.Count -gt 0) {
        Write-Error ""
        Write-Error "!!! ALERT: The following nodes have crashed: $($crashedNodes -join ', ')"
        Write-Error ""
        Write-Error "Detailed report saved to: $ReportFile"
        Write-Error ""
        
        # Collect crash logs
        foreach ($node in $crashedNodes) {
            $crashLog = "$DiagDir\crash_${node}_$Timestamp.log"
            $logFile = "$LogDir\$node.log"
            if (Test-Path $logFile) {
                Copy-Item $logFile $crashLog -Force
                Write-Error "Crash log copied to: $crashLog"
            }
        }
    }
    
    if ($Continuous) {
        Start-Sleep -Seconds $Interval
    }
    
} while ($Continuous)

Write-Info ""
Write-Info "Diagnostic report saved to: $ReportFile"
