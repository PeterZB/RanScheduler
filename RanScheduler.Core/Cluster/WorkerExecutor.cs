using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.RanTask;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Job;
using SqlSugar;
using static RanScheduler.Core.Cluster.ClusterNodeService;
using System.Collections.Concurrent;

namespace RanScheduler.Core.Cluster;

public class WorkerExecutor : IDisposable
{
    private readonly ClusterNode _clusterNode;
    private readonly ClusterGrpcClient _grpcClient;
    private readonly ISqlSugarClient _db;
    private readonly IJobDistributor _distributor;
    private readonly ILeaderElection _election;
    private readonly JobSyncService _jobSyncService;
    private readonly DllFileManager _dllFileManager;
    private readonly ClusterConfig _clusterConfig;
    private Timer? _heartbeatTimer;
    private Timer? _assignmentCheckTimer;
    private Timer? _jobSyncTimer;
    private bool _isRunning = false;
    private int _assignmentScanRunning = 0;
    private DateTime _lastCacheCleanupUtc = DateTime.MinValue;

    /// <summary>
    /// 是否已成功注册到 Leader 并在跑心跳与认领扫描：只有 ready 的执行器才认得下台账行。
    /// </summary>
    public bool IsRunning => _isRunning;

    //private readonly Dictionary<long, SupervisedTask<JobExecuteResult>> _runningJobs = new();
    private readonly ConcurrentDictionary<long, byte> _runningJobs = new();
    private readonly string _localDllCachePath;
    private readonly TaskSupervisor _taskSupervisor;    
    public WorkerExecutor(ClusterNode clusterNode, string leaderAddress, ClusterConfig config, string localDllCachePath, TaskSupervisor taskSupervisor)
    {
        _clusterNode = clusterNode;
        _grpcClient = new ClusterGrpcClient(leaderAddress, clusterNode.NodeId, clusterNode.NodeAddress, config);
        _db = DbFactory.GetClient();
        _distributor = new JobDistributor(_db, config);
        _clusterConfig = config;
        _election = new LeaderElection(_db, config);
        _localDllCachePath = localDllCachePath;
        _taskSupervisor = taskSupervisor;
        // 初始化 DllFileManager
        // Worker 节点通过 gRPC 从 Leader 获取 DLL
        IDllFileStore fileStore = new RemoteLeaderDllStore(_grpcClient);
        _dllFileManager = new DllFileManager(fileStore, localDllCachePath);
        LoggerManager.LogSystem(LogLevel.Information,"[System] WorkerExecutor Using gRPC to download DLLs from Leader");
        
        // 初始化 JobSyncService
        _jobSyncService = new JobSyncService(_db, _dllFileManager, clusterNode.NodeId);
    }

    public async Task StartAsync()
    {
        LoggerManager.LogSystem(LogLevel.Information,"[System] Starting Worker executor...");
        
        // Connect to Leader with retry
        var maxRetries = 10;
        var retryDelay = TimeSpan.FromSeconds(3);
        RegistrationResult? result = null;
        
        for (int i = 0; i < maxRetries; i++)
        {
            try
            {
                // Connect and wait for channel to be ready
                await _grpcClient.ConnectAsync();
                
                // Wait a bit for server to be fully ready
                await Task.Delay(500);
                
                result = await _grpcClient.RegisterAsync();
                if (result.Success)
                {
                    LoggerManager.LogSystem(LogLevel.Information,"[System] Successfully registered with Leader");
                    break;
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,$"[System] Attempt {i + 1}/{maxRetries} failed: {ex.Message}");
                if (i < maxRetries - 1)
                {
                    await Task.Delay(retryDelay);
                }
            }
        }
        
        if (result == null || !result.Success)
        {
            throw new InvalidOperationException($"Failed to register with Leader after {maxRetries} attempts");
        }

        _isRunning = true;

        // 全量同步 Job 定义
        if (_jobSyncService != null)
        {
            LoggerManager.LogSystem(LogLevel.Information,"[System] Worker Starting initial job sync...");
            await _jobSyncService.FullSyncAsync();
            LoggerManager.LogSystem(LogLevel.Information,"[System] Worker Job sync completed");
            
            // 启动定期增量同步（每 30 秒）
            _jobSyncTimer = new Timer(async _ => await IncrementalSyncAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        }

        // Start heartbeat timer
        _heartbeatTimer = new Timer(async _ => 
        { 
            try { await SendHeartbeatAsync(); } 
            catch (Exception ex) { LoggerManager.LogSystem(LogLevel.Error, "[System] Heartbeat timer error", ex); } 
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

        // Start assignment check timer
        _assignmentCheckTimer = new Timer(async _ => 
        { 
            try { await CheckAssignmentsAsync(); } 
            catch (Exception ex) { LoggerManager.LogSystem(LogLevel.Error, "[System] Assignment check timer error", ex); } 
        }, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));

        LoggerManager.LogSystem(LogLevel.Information,"[System] Worker executor started");
    }

    private async Task IncrementalSyncAsync()
    {
        if (!_isRunning || _jobSyncService == null) return;
        
        try
        {
            LoggerManager.LogSystem(LogLevel.Debug,"[System] Worker Starting incremental job sync...");
            await _jobSyncService.IncrementalSyncAsync();
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"[System] Worker Incremental sync failed", ex);
        }
    }

    private async Task SendHeartbeatAsync()
    {
        if (!_isRunning) return;

        try
        {
            var metrics = new Dictionary<string, string>
            {
                ["running_jobs"] = _runningJobs.Count.ToString()
            };
            foreach (var runtime in RuntimeDetector.GetCached())
            {
                metrics[$"runtime_{runtime.Name}"] = runtime.Available ? runtime.Version : string.Empty;
            }

            var response = await _grpcClient.SendHeartbeatAsync(_runningJobs.Count, metrics);
            
            if (!response.Accepted)
            {
                LoggerManager.LogSystem(LogLevel.Warning,"[System] Heartbeat was not accepted by Leader, falling back to DB heartbeat");
                await _clusterNode.UpdateHeartbeatAsync();
            }
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Warning,$"[System] gRPC heartbeat failed: {ex.Message}. Falling back to DB heartbeat.");
            try
            {
                 _clusterNode.TaskCount = _runningJobs.Count;  
                // gRPC 不可用时，直接更新数据库中的 last_heartbeat 作为兜底
                await _clusterNode.UpdateHeartbeatAsync();
            }
            catch (Exception dbEx)
            {
                LoggerManager.LogSystem(LogLevel.Error,"[System] DB heartbeat fallback also failed", dbEx);
            }
        }
    }

    /// <summary>
    /// 认领扫描：只处理本节点名下 Assigned 的行，靠一条条件更新赢得认领。
    /// 同一 Job 在本节点串行执行，未开始的行留在台账里（不会被跳过丢掉），执行完自然会被下一轮取走。
    /// </summary>
    private async Task CheckAssignmentsAsync()
    {
        if (!_isRunning) return;

        // 上一轮未结束时跳过本次 tick，避免同一进程并发认领同一批行
        if (Interlocked.CompareExchange(ref _assignmentScanRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            // 顺手做本地缓存维护（6 小时一次）：只清超期且没有被任何任务钉选的版本
            await MaintainLocalCacheAsync();

            // 认领必须携带当前 Leader 锁的任期：旧 Leader 写入的行不会被任何人执行
            var epoch = await _election.GetCurrentEpochAsync();
            if (epoch <= 0)
            {
                LoggerManager.LogSystem(LogLevel.Debug,"[System] 当前无有效 Leader 租约，跳过本次认领");
                return;
            }

            // 先清掉错过窗口的 Assigned：否则恢复策略会把数天前的 firing 反复重投
            var graceSeconds = _clusterConfig.AssignmentMisfireGraceSeconds > 0
                ? _clusterConfig.AssignmentMisfireGraceSeconds
                : 300;
            var cutoff = DateTimeOffset.UtcNow.AddSeconds(-graceSeconds).ToUnixTimeMilliseconds();
            var expired = await _distributor.ExpireStaleAssignmentsAsync(
                cutoff, _clusterConfig.MaxAssignmentRetries, DateTime.UtcNow);
            if (expired > 0)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Expired {expired} stale assignment(s) older than {graceSeconds}s (misfire grace).");
            }

            // Check for new assignments from database
            var pendingAssignments = await _distributor.GetPendingAssignmentsAsync(_clusterNode.NodeId);
            
            foreach (var assignment in pendingAssignments)
            {
                if (_runningJobs.ContainsKey(assignment.JobId))
                {
                    continue;
                }

                if (!await _distributor.TryClaimAssignmentAsync(assignment.AssignmentId, _clusterNode.NodeId, epoch, DateTime.UtcNow))
                {
                    LoggerManager.LogSystem(LogLevel.Debug,
                        $"[System] Job {assignment.JobId} firing {assignment.FiringTime} 认领失败（状态或任期已变化），跳过");
                    continue;
                }

                _runningJobs.TryAdd(assignment.JobId, 0);

                // 安全启动，确保异常被捕获
                _ = ExecuteClaimedJobAsync(assignment).ContinueWith(t => 
                {
                    if (t.IsFaulted)
                    {
                        LoggerManager.LogSystem(LogLevel.Error, $"[System] Job {assignment.JobId} execution faulted", t.Exception?.GetBaseException());
                    }
                }, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"[System] Error checking assignments", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _assignmentScanRunning, 0);
        }
    }

    /// <summary>
    /// 执行一个已经认领成功的 firing：结果只按 assignment_id 定向回写，行被回收重投后不会覆盖新owner的状态。
    /// </summary>
    private async Task ExecuteClaimedJobAsync(JobAssignmentEntity assignment)
    {
        try
        {
            LoggerManager.LogSystem(LogLevel.Information, $"[System] Worker Starting execution of job {assignment.JobId} firing {assignment.FiringTime}");

            // Load the job from sync service
            TimeJob? job = null;
            if (_jobSyncService != null)
            {
                job = _jobSyncService.GetJob(assignment.JobId);
                if (job == null)
                {
                    job = await _jobSyncService.ReloadJobAsync(assignment.JobId);
                    if (job != null)
                    {
                        LoggerManager.LogSystem(LogLevel.Information,
                            $"[System] Worker reloaded job {assignment.JobId} from database (sync cache miss)");
                    }
                }
            }

            // Check if this node can execute this job
            if (job != null && _jobSyncService != null && !_jobSyncService.CanExecuteOnThisNode(job))
            {
                throw new InvalidOperationException($"Job {assignment.JobId} (Type: {job.JobSourceType}) cannot execute on node {_clusterNode.NodeId}. Check AllowedNodes configuration.");
            }

            // Execute the job
            if (job == null)
            {
                LoggerManager.LogSystem(LogLevel.Warning, $"[System] Worker Job {assignment.JobId} not found in local sync cache, skipping");
                await ReportCompletionAsync(
                    assignment,
                    AssignmentStatus.Failed,
                    "Job not found in local sync cache",
                    null);
                return;
            }
            LoggerManager.LogSystem(LogLevel.Information,$"[System] Worker Executing job {job.JobName} (ID: {job.JobId}, Type: {job.JobSourceType}) on {_clusterNode.NodeId}");

            // 使用 UnifiedJobExecutor 统一执行管线（含 Retry、Timeout、Once 持久化）
            var executor = new JobExecutorDispatcher();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var result = await executor.ExecuteAsync(
                assignment.JobId,
                _taskSupervisor,
                _jobSyncService,
                _dllFileManager,
                _clusterNode.NodeId);
            stopwatch.Stop();

            await ReportCompletionAsync(
                assignment,
                result?.IsSuccess == true ? AssignmentStatus.Completed : AssignmentStatus.Failed,
                result?.ExecuteLog,
                stopwatch.ElapsedMilliseconds);

            LoggerManager.LogSystem(LogLevel.Information, $"[System] Worker Job {assignment.JobId} completed in {stopwatch.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error, $"[System] Worker Job {assignment.JobId} failed", ex);

            try
            {
                await ReportCompletionAsync(assignment, AssignmentStatus.Failed, ex.Message, null);
            }
            catch (Exception reportEx)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[System] Worker 上报 Job {assignment.JobId} 失败状态时出错", reportEx);
            }
        }
        finally
        {
            _runningJobs.TryRemove(assignment.JobId, out _);
        }
    }

    /// <summary>
    /// 本地 DLL 缓存的维护：每 6 小时清一次 7 天未访问、且没有被任务钉选的版本。
    /// </summary>
    /// <remarks>
    /// 缓存只增不减会让每个改过的版本在用过它的节点上永久留一份。钉选版本的哈希来自
    /// <see cref="JobSyncService.GetPinnedAssemblyHashes"/>；正在加载的文件删不掉，留给下一轮。
    /// </remarks>
    private async Task MaintainLocalCacheAsync()
    {
        var interval = TimeSpan.FromHours(6);
        if (DateTime.UtcNow - _lastCacheCleanupUtc < interval)
        {
            return;
        }

        _lastCacheCleanupUtc = DateTime.UtcNow;

        try
        {
            var pinned = _jobSyncService.GetPinnedAssemblyHashes();
            var deleted = await _dllFileManager.CleanupCacheAsync(TimeSpan.FromDays(7), pinned);
            if (deleted > 0)
            {
                LoggerManager.LogSystem(LogLevel.Information,
                    $"[System] DllManager 清理了 {deleted} 个过期缓存版本（保护 {pinned.Count} 个钉选版本）");
            }
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Warning, "[System] DllManager 本地缓存回收失败", ex);
        }
    }

    /// <summary>
    /// 上报执行结果：Leader 侧只留痕，台账状态由本节点按 assignment_id 定向写入。
    /// </summary>
    private async Task ReportCompletionAsync(JobAssignmentEntity assignment, AssignmentStatus status, string? message, long? executionTimeMs)
    {
        await _grpcClient.ReportJobStatusAsync(
            assignment.JobId,
            status == AssignmentStatus.Completed ? JobExecutionStatus.Success : JobExecutionStatus.Failed,
            message ?? "Completed",
            executionTimeMs ?? 0);

        var written = await _distributor.CompleteAssignmentAsync(
            assignment.AssignmentId,
            _clusterNode.NodeId,
            status,
            message,
            DateTime.UtcNow);

        if (!written)
        {
            // 行已被回收/重投：本次结果作废，由新 owner 负责该 firing 的最终状态
            LoggerManager.LogSystem(LogLevel.Warning,
                $"[System] Job {assignment.JobId} firing {assignment.FiringTime} 的结果未落地（行已被回收或换节点），忽略本次写入");
        }
    }

    public void Stop()
    {
        _isRunning = false;
        _heartbeatTimer?.Dispose();
        _assignmentCheckTimer?.Dispose();
        _jobSyncTimer?.Dispose();
        LoggerManager.LogSystem(LogLevel.Information,"[System] Worker Executor stopped");
    }

    public void Dispose()
    {
        Stop();
        _grpcClient.Dispose();
    }
}
