using RanScheduler.Core.Admin;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Job;
using RanScheduler.Core.Log.Provider;
using RanScheduler.Core.PlugIn;
using RanScheduler.Core.RanTask.Collector;
using RanScheduler.Core.RanTask.Plugin;
using SqlSugar;
using System.IO;

namespace RanScheduler.Core.Cluster;

public class ClusterEngine : AbstractEngine
{
    private readonly ClusterConfig _clusterConfig;
    private readonly ClusterNode _clusterNode;
    private readonly ILeaderElection _election;
    private readonly IJobDistributor _distributor;
    private readonly ISqlSugarClient _db;
    private Timer? _electionTimer;
    private Timer? _healthCheckTimer;
    private bool _isRunning = false;
    private ClusterService? _clusterService;
    private WorkerExecutor? _workerExecutor;
    private AdminServiceHost? _adminServiceHost;
    // 定时器回调重入标记：上一轮未结束时跳过本次 tick
    private int _electionTickRunning = 0;
    private int _healthCheckTickRunning = 0;
    // 当前 WorkerExecutor 绑定的 Leader 地址，以及"重建执行器"的重入标记
    private string? _workerExecutorLeaderAddress;
    private int _workerReconnectRunning = 0;
    // 存储端版本保留：Leader 侧每 6 小时裁剪一次（配置 dll_versions_to_keep）
    private IDllFileStore? _dllStore;
    private DateTime _lastStoragePruneUtc = DateTime.MinValue;

    [Obsolete("Use ClusterEngine(AppConfig config) instead")]
    public ClusterEngine(string filePath = "") : base(filePath)
    {
        // Load configuration first
        LoadConfiguration(filePath);
        
        _clusterConfig = Config.Cluster ?? throw new InvalidOperationException("Cluster config required for distributed mode");
        _db = DbFactory.GetClient();
        _clusterNode = new ClusterNode(_db, _clusterConfig);
        _election = new LeaderElection(_db, _clusterConfig);
        _distributor = new JobDistributor(_db, _clusterConfig);
        
        // 初始化 JobReader - 集群模式使用数据库读取任务
        JobReader = new DbJobReader();
        
        // 构建插件（设置 TaskSupervisor 的 PluginManager）
        BuildPlugin();
    }
    
    public ClusterEngine(AppConfig config) : base()
    {
        Config = config ?? throw new ArgumentNullException(nameof(config));
        
        this.RunMode = RanScheduler.Core.Engine.EngineRunMode.Distributed;
        DbFactory.ConnectionString = Config.Db.ConnStr;
        DbFactory.DatabaseType = Config.Db.Type;
        
        _clusterConfig = Config.Cluster ?? throw new InvalidOperationException("Cluster config required for distributed mode");
        _db = DbFactory.GetClient();
        _clusterNode = new ClusterNode(_db, _clusterConfig);
        _election = new LeaderElection(_db, _clusterConfig);
        _distributor = new JobDistributor(_db, _clusterConfig);
        JobReader = new DbJobReader();
        BuildPlugin();
        
        LoggerManager.LogSystem(LogLevel.Information,"ClusterEngine initialized with pre-loaded config");
    }
    
    private void LoadConfiguration(string filePath)
    {
        try
        {
            var configPath = string.IsNullOrEmpty(filePath) ? "schedule.yaml" : filePath;
            var config = ConfigurationLoader.LoadConfiguration(configPath);
            
            Config = config;
            LoggerManager.LogSystem(LogLevel.Information,"Cluster configuration loaded and validated successfully");
            
            this.RunMode = (RanScheduler.Core.Engine.EngineRunMode)Config.Mode;
            DbFactory.ConnectionString = Config.Db.ConnStr;
            DbFactory.DatabaseType = Config.Db.Type;
        }
        catch (ConfigurationException ex)
        {
            // 配置验证错误已经通过 LoggerManager 输出
            LoggerManager.LogSystem(LogLevel.Error,"Configuration validation failed: ", ex);
            throw;
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"Unexpected error while loading configuration", ex);
            throw;
        }
    }

    public void BuildPlugin()
    {
        // 注意：日志提供程序应在 Program.cs 中统一注册
        // 这里只注册监控插件
        this.Plugins.RegisterPlugin(new MetricsPlugin(new MetricsCollector()));
        this.Plugins.RegisterPlugin(new LoggingPlugin());
        this.TaskSupervisor.SetPluginManger(this.Plugins);
    }

    public override void Start()
    {
        // 所有节点都启动时间轮（用于调度本地 Memory Jobs）
        base.Start();
        
        LoggerManager.LogSystem(LogLevel.Information,$"Starting cluster node {_clusterNode.NodeId} at {_clusterNode.NodeAddress}");
        DistributedContext.NodeId = _clusterNode.NodeId;
        DistributedContext.LeaderEpoch = 0;
        
        // 异步启动选举流程（选举完成后才会启动 WorkerExecutor）
        Task.Run(async () =>
        {
            try
            {
                await _clusterNode.RegisterAsync();
                LoggerManager.LogSystem(LogLevel.Information,"Node registered in cluster");
                await TryBecomeLeaderAsync();
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, "Failed to start cluster node", ex);
            }
        });
        
        _electionTimer = new Timer(_ => OnElectionTimerElapsed(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        _isRunning = true;
        LoggerManager.LogSystem(LogLevel.Information,"Cluster engine started");
        
        // Start Admin gRPC service for CLI management
        if (EnableAdminService)
        {
            try
            {
                _adminServiceHost = new AdminServiceHost(_clusterConfig.NodeAddress, this, _db, _clusterConfig.NodeId);
                _adminServiceHost.Start();
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[System] Failed to start Admin service: {ex.Message}");
            }
        }
    }

    private async Task StartWorkerExecutorAsync(string leaderAddress)
    {
        try
        {
            var localDllCachePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "dll-cache", _clusterNode.NodeId);
            
            // 先停止并释放旧的 WorkerExecutor
            _workerExecutor?.Stop();
            _workerExecutor?.Dispose();
            
            // 创建并启动新的 WorkerExecutor，连接指定的 Leader
            _workerExecutor = new WorkerExecutor(_clusterNode, leaderAddress, _clusterConfig, localDllCachePath, TaskSupervisor);
            await _workerExecutor.StartAsync();

            _workerExecutorLeaderAddress = leaderAddress;
            LoggerManager.LogSystem(LogLevel.Information,$"WorkerExecutor started, connecting to Leader at {leaderAddress}");
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error, $"Failed to start WorkerExecutor with Leader {leaderAddress}", ex);
            throw;
        }
    }

    private async Task TryBecomeLeaderAsync()
    {
        try
        {
            var epoch = await _election.TryAcquireLeadershipAsync(_clusterNode.NodeId);
            if (epoch > 0)
            {
                await _clusterNode.UpdateRoleAsync(NodeRole.Leader);
                await BecomeLeaderAsync(epoch);
            }
            else
            {
                await _clusterNode.UpdateRoleAsync(NodeRole.Worker);
                await BecomeWorkerAsync();
            }
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"Error in TryBecomeLeader", ex);
        }
    }

    private async Task BecomeLeaderAsync(long epoch)
    {
        LoggerManager.LogSystem(LogLevel.Information, $"Node {_clusterNode.NodeId} became LEADER (epoch={epoch})");
        DistributedContext.LeaderNodeId = _clusterNode.NodeId;
        DistributedContext.LeaderEpoch = epoch;
        
        // 启动 gRPC 服务
        StartGrpcServer();
        await Task.Delay(3000);
        LoggerManager.LogSystem(LogLevel.Information,"gRPC server ready");
        
        // Leader 启动自己的 WorkerExecutor（连接自己）
        try
        {
            await StartWorkerExecutorAsync(_clusterConfig.NodeAddress);
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"Leader failed to start WorkerExecutor", ex);
        }
        
        // 启动健康检查（包含失联节点回收、租约超时回收与失败重试）
        _healthCheckTimer?.Dispose();
        _healthCheckTimer = new Timer(_ => OnHealthCheckTimerElapsed(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private void StartGrpcServer()
    {
        // Leader 分发的就是 dll_storage 里的文件。存储不可用（配置的 UNC 共享不存在、
        // 网络盘未挂载、类型不支持、无写权限）时不能把整个 Leader 启动流程带崩：
        // 否则 gRPC 服务与 Leader 自己的 WorkerExecutor 都不会启动，节点心跳停止，
        // 30 秒后所有派单都报 "No nodes available"——现象是"选了 Leader 但从不执行"。
        // 这里降级为"无 DLL 存储"并给出明确日志：非 Dll 任务仍能正常调度，
        // Dll 任务会以下载失败收场（比整台引擎不可用更容易定位）。
        IDllFileStore? dllStore = null;
        if (_clusterConfig.DllStorage != null)
        {
            try
            {
                dllStore = DllFileStoreFactory.Create(_clusterConfig.DllStorage);
            }
            catch (Exception ex)
            {
                var storageType = _clusterConfig.DllStorage.Type ?? "(null)";
                string? storagePath = null;
                if (_clusterConfig.DllStorage.Config != null
                    && _clusterConfig.DllStorage.Config.TryGetValue("path", out var configuredPath))
                {
                    storagePath = configuredPath;
                }
                LoggerManager.LogSystem(LogLevel.Error,
                    $"[System] DLL storage init failed (type={storageType}, path={storagePath ?? "(none)"}). " +
                    "Leader continues WITHOUT DLL storage: non-Dll jobs can still be scheduled, " +
                    "Dll jobs will fail to fetch assemblies. Check cluster.dll_storage.config.path.", ex);
            }
        }

        _dllStore = dllStore;
        _clusterService = new ClusterService(this, _clusterNode, dllStore);
        _clusterService.Start(_clusterConfig.NodeAddress);
    }

    private async Task BecomeWorkerAsync()
    {
        LoggerManager.LogSystem(LogLevel.Information,$"Node {_clusterNode.NodeId} became WORKER");
        
        // Worker 查询 Leader 地址并启动 WorkerExecutor
        var leaderAddress = await GetLeaderAddressAsync();
        if (!string.IsNullOrEmpty(leaderAddress))
        {
            try
            {
                await StartWorkerExecutorAsync(leaderAddress);
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"Worker failed to connect to Leader at {leaderAddress}", ex);
            }
        }
        else
        {
            // 连接失败或暂时没有 Leader 时由 EnsureWorkerExecutor 在后续选举周期继续重试
            LoggerManager.LogSystem(LogLevel.Warning,"No Leader found yet, WorkerExecutor not started. Will retry when Leader is elected.");
        }
        
        await _clusterNode.RegisterAsync();
        LoggerManager.LogSystem(LogLevel.Information,"Node registered in cluster");
    }

    /// <summary>
    /// 解析当前 Leader 的地址。
    /// </summary>
    /// <remarks>
    /// 判定规则在 <see cref="LeaderResolutionPolicy.SelectLeader"/>：只认心跳在
    /// <c>node_offline_seconds</c> 窗口内的行，避免把新加入的节点指到故障转移后残留的死 Leader 上。
    /// </remarks>
    private async Task<string?> GetLeaderAddressAsync()
    {
        var nodes = await _clusterNode.GetAllNodesAsync();
        var offlineAfter = TimeSpan.FromSeconds(_clusterConfig.NodeOfflineSeconds);
        return LeaderResolutionPolicy.SelectLeader(nodes, DateTime.UtcNow, offlineAfter)?.NodeAddress;
    }

    /// <summary>
    /// Worker 侧自愈：执行器不可用、或解析到的 Leader 地址与当前绑定的不一致时重建执行器。
    /// </summary>
    /// <remarks>
    /// 重建在后台进行：<see cref="WorkerExecutor.StartAsync"/> 连接失败时要重试十几次，直接 await 会
    /// 把选举循环堵住。同一时刻只允许一个重建在跑，失败留给下一个选举周期再试。
    /// </remarks>
    private void EnsureWorkerExecutor()
    {
        if (!_isRunning || _clusterNode.Role == NodeRole.Leader)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _workerReconnectRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var leaderAddress = await GetLeaderAddressAsync();
                if (string.IsNullOrEmpty(leaderAddress))
                {
                    return;
                }

                if (_workerExecutor is { IsRunning: true } && leaderAddress == _workerExecutorLeaderAddress)
                {
                    return;
                }

                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Worker 重建执行器：Leader={leaderAddress}（当前绑定={_workerExecutorLeaderAddress ?? "无"}）");
                await StartWorkerExecutorAsync(leaderAddress);
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, "[System] Worker 重建执行器失败，下个选举周期重试", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _workerReconnectRunning, 0);
            }
        });
    }

    /// <summary>
    /// 选举定时器回调：上一轮未结束时跳过本次 tick，避免定时器线程并发进入选举流程。
    /// </summary>
    private async void OnElectionTimerElapsed()
    {
        if (Interlocked.CompareExchange(ref _electionTickRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await ElectionLoopAsync();
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error, "[System] Election timer tick failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _electionTickRunning, 0);
        }
    }

    /// <summary>
    /// 健康检查定时器回调：上一轮未结束时跳过本次 tick。
    /// </summary>
    private async void OnHealthCheckTimerElapsed()
    {
        if (Interlocked.CompareExchange(ref _healthCheckTickRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await HealthCheckLoopAsync();
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error, "[System] Health check timer tick failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _healthCheckTickRunning, 0);
        }
    }

    private async Task ElectionLoopAsync()
    {
        if (!_isRunning) return;
        try
        {
            if (_clusterNode.Role == NodeRole.Leader)
            {
                var epoch = await _election.RenewLeadershipAsync(_clusterNode.NodeId);
                if (epoch <= 0)
                {
                    LoggerManager.LogSystem(LogLevel.Warning,"Leader lock renewal failed, stepping down");
                    await StepDownAsync();
                }
                else
                {
                    // 任期以数据库为准：本地值只用于写入前自查
                    DistributedContext.LeaderEpoch = epoch;
                }
            }
            else
            {
                var epoch = await _election.TryAcquireLeadershipAsync(_clusterNode.NodeId);
                if (epoch > 0)
                {
                    LoggerManager.LogSystem(LogLevel.Information,$"Acquired leadership, promoting to Leader (epoch={epoch})");
                    await _clusterNode.UpdateRoleAsync(NodeRole.Leader);
                    await BecomeLeaderAsync(epoch);
                }
                else
                {
                    // 抢锁失败说明当前有 Leader：确认执行器绑定在它身上，否则重连
                    EnsureWorkerExecutor();
                }
            }
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"Election loop error", ex);

            // 续约结果未知时不能继续按旧任期派单：读回确认，确认不了就降级
            if (_clusterNode.Role == NodeRole.Leader && !await StillHoldsLeaseAsync())
            {
                LoggerManager.LogSystem(LogLevel.Warning,"Leader 任期无法确认，降级为 Worker");
                try
                {
                    await StepDownAsync();
                }
                catch (Exception stepDownEx)
                {
                    LoggerManager.LogSystem(LogLevel.Error,"Step down failed", stepDownEx);
                }
            }
        }
    }

    /// <summary>
    /// 读回确认本节点是否仍持有当前任期；读取失败按"不持有"处理（fail-closed）。
    /// </summary>
    private async Task<bool> StillHoldsLeaseAsync()
    {
        try
        {
            var epoch = await _election.GetCurrentEpochAsync(_clusterNode.NodeId);
            return epoch > 0 && epoch == DistributedContext.LeaderEpoch;
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Warning, $"[System] 确认 Leader 任期失败：{ex.Message}");
            return false;
        }
    }

    private async Task HealthCheckLoopAsync()
    {
        if (_clusterNode.Role != NodeRole.Leader) return;

        try
        {
            // 任期自查：旧 Leader 不得再标记节点或重投分配
            var epoch = await _election.GetCurrentEpochAsync(_clusterNode.NodeId);
            if (epoch <= 0 || epoch != DistributedContext.LeaderEpoch)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] 健康检查跳过：本节点已不持有任期（本地 epoch={DistributedContext.LeaderEpoch}，锁 epoch={epoch}）");
                return;
            }

            var now = DateTime.UtcNow;
            var offlineAfter = TimeSpan.FromSeconds(_clusterConfig.NodeOfflineSeconds);

            // 1. 心跳超时的节点标记为 Offline（心跳恢复时会写回 Online）
            //    判定见 LeaderResolutionPolicy.ShouldMarkOffline：不按角色过滤，
            //    否则故障转移后已死 Leader 的行会永远留在 cluster_nodes 里冒充在线 Leader。
            var allNodes = await _clusterNode.GetAllNodesAsync();
            var suspectedNodes = allNodes
                .Where(n => LeaderResolutionPolicy.ShouldMarkOffline(n, _clusterNode.NodeId, now, offlineAfter))
                .ToList();

            foreach (var node in suspectedNodes)
            {
                LoggerManager.LogSystem(LogLevel.Warning,$"Node {node.NodeId} (role={node.NodeRole}) suspected offline");
                await HandleNodeFailureAsync(node.NodeId);
            }

            // 2. 统一回收：失联节点上的行、超租约的行、失败重试行、旧任期的未开始行
            var unavailableNodeIds = await GetUnavailableNodeIdsAsync(now, offlineAfter);
            await RecoverAssignmentsAsync(epoch, unavailableNodeIds, now);

            // 3. 存储端版本保留：按"每个程序集最近 N 个版本"裁剪，钉选版本永不删
            await PruneDllStorageAsync();
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,"Health check error", ex);
        }
    }

    /// <summary>
    /// 存储端的版本保留：每 6 小时按 <c>dll_versions_to_keep</c> 裁剪一次。
    /// </summary>
    /// <remarks>
    /// 只在 Leader 上跑（存储是 Leader 侧的共享目录）。被任务钉选（<c>JobAssemblyHash</c>）的版本
    /// 通过 <paramref name="protectedHashes"/> 传入，永远不删；最新一份也永远保留。
    /// 裁剪失败只记 warning——它不该影响调度与回收。
    /// </remarks>
    private async Task PruneDllStorageAsync()
    {
        var keep = _clusterConfig.DllVersionsToKeep;
        if (keep < 0 || _dllStore is not SharedFolderDllStore shared)
        {
            return;
        }

        var interval = TimeSpan.FromHours(6);
        if (DateTime.UtcNow - _lastStoragePruneUtc < interval)
        {
            return;
        }

        _lastStoragePruneUtc = DateTime.UtcNow;

        try
        {
            var pinned = await LoadPinnedAssemblyHashesAsync();
            var deleted = 0;

            foreach (var directory in Directory.GetDirectories(shared.BasePath))
            {
                var assemblyName = Path.GetFileName(directory);
                deleted += await shared.PruneVersionsAsync(assemblyName, keep, pinned);
            }

            if (deleted > 0)
            {
                LoggerManager.LogSystem(LogLevel.Information,
                    $"[System] Dll storage pruned {deleted} version(s), keeping {keep} per assembly (pinned: {pinned.Count})");
            }
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Warning, "[System] Dll storage pruning failed", ex);
        }
    }

    /// <summary>
    /// 所有任务钉选的程序集哈希（<c>JobAssemblyHash</c> 非空），版本保留时必须保护它们。
    /// </summary>
    private async Task<IReadOnlySet<string>> LoadPinnedAssemblyHashesAsync()
    {
        var hashes = await _db.Queryable<TimeJob>()
            .Where(job => job.JobAssemblyHash != null && job.JobAssemblyHash != string.Empty)
            .Select(job => job.JobAssemblyHash!)
            .ToListAsync();

        return hashes
            .Where(hash => !string.IsNullOrWhiteSpace(hash))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task HandleNodeFailureAsync(string nodeId)
    {
        try
        {
            await _clusterNode.MarkOfflineAsync(nodeId);
            LoggerManager.LogSystem(LogLevel.Information,$"Marked node {nodeId} as offline");
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error, $"Failed to handle node failure for {nodeId}", ex);
        }
    }

    /// <summary>
    /// 失联节点集合：状态为 Offline，或心跳超过阈值未更新。Leader 自己不算失联（它正在执行本循环）。
    /// </summary>
    private async Task<HashSet<string>> GetUnavailableNodeIdsAsync(DateTime now, TimeSpan offlineAfter)
    {
        using var db = DbFactory.GetClient();
        if (db == null) return new HashSet<string>();

        var nodes = await db.Queryable<ClusterNodeEntity>().ToListAsync();
        return nodes
            .Where(n => n.NodeId != _clusterNode.NodeId
                && (n.Status == (int)NodeStatus.Offline || now - n.LastHeartbeat > offlineAfter))
            .Select(n => n.NodeId)
            .ToHashSet();
    }

    /// <summary>
    /// 台账回收：把失联/超租约/失败的行重投到新节点，重试预算用尽的行置为终态 Failed。
    /// 所有写入都是带 (Epoch, Status, RetryCount) 乐观并发条件的更新，多个 Leader 同时回收只有一方能改到行。
    /// </summary>
    private async Task RecoverAssignmentsAsync(long epoch, HashSet<string> unavailableNodeIds, DateTime now)
    {
        using var db = DbFactory.GetClient();
        if (db == null) return;

        var lease = TimeSpan.FromSeconds(_clusterConfig.AssignmentLeaseSeconds);
        var maxRetries = _clusterConfig.MaxAssignmentRetries;

        // 终态 Failed 的行（重试预算已耗尽）不再载入：否则每轮健康检查都要把上万个
        // 历史 firing 读进内存，却对它们做不出任何决策。
        var rows = await db.Queryable<JobAssignmentEntity>()
            .Where(x => x.Status != (int)AssignmentStatus.Completed
                && (x.Status != (int)AssignmentStatus.Failed || x.RetryCount < maxRetries))
            .ToListAsync();

        if (rows.Count == 0) return;

        // 任务被删除后，它遗留的台账行永远不会执行。这里一次性批量收尾（并按"一个 Job 一条日志"
        // 汇总），而不是逐行 TryMarkFailed：逐行更新不会推进 RetryCount，下一轮又会被判定为
        // "Failed 但还有重试预算"，于是每 5 秒重复写库 + 重复告警。
        var jobsById = (await db.Queryable<TimeJob>().ToListAsync())
            .GroupBy(job => job.JobId)
            .ToDictionary(group => group.Key, group => group.First());
        var knownJobIds = jobsById.Keys.ToHashSet();
        var orphans = OrphanAssignmentPolicy.SelectOrphans(rows, knownJobIds);
        if (orphans.Count > 0)
        {
            var expired = await ExpireOrphanAssignmentsAsync(db, orphans, now, maxRetries);
            var orphanJobIds = string.Join(",", orphans.Select(row => row.JobId).Distinct().OrderBy(id => id));
            LoggerManager.LogSystem(LogLevel.Warning,
                $"[System] 清理 {orphans.Count} 条孤儿台账（任务已删除：{orphanJobIds}），" +
                $"置为 Failed 并耗尽重试预算（实际更新 {expired} 行）");
            rows = rows.Where(row => knownJobIds.Contains(row.JobId)).ToList();
            if (rows.Count == 0) return;
        }

        var availableNodes = await _distributor.GetAvailableNodesAsync();
        var loggedNoNode = false;

        foreach (var row in rows)
        {
            try
            {
                var nodeUnavailable = unavailableNodeIds.Contains(row.NodeId);
                var decision = AssignmentRecoveryPolicy.Decide(row, now, epoch, lease, maxRetries, nodeUnavailable);
                if (decision.Action == AssignmentRecoveryAction.None) continue;

                if (decision.Action == AssignmentRecoveryAction.GiveUp)
                {
                    if (await _distributor.TryMarkFailedAsync(row, decision.Reason, now))
                    {
                        LoggerManager.LogSystem(LogLevel.Error,
                            $"[System] Job {row.JobId} firing {row.FiringTime} {decision.Reason}，停止重试并置为 Failed");
                    }
                    continue;
                }

                if (availableNodes.Count == 0)
                {
                    if (!loggedNoNode)
                    {
                        LoggerManager.LogSystem(LogLevel.Warning, "[System] 当前无可用节点，待回收的分配保留到下次健康检查");
                        loggedNoNode = true;
                    }
                    continue;
                }

                if (!jobsById.TryGetValue(row.JobId, out var job))
                {
                    // 删除竞态：本轮载入之后任务才被删；下一轮会走上面的孤儿批量清理。
                    continue;
                }

                // 换节点：优先避开当前节点，避免把行原地投回失联节点
                var candidates = availableNodes.Where(n => n.NodeId != row.NodeId).ToList();
                if (candidates.Count == 0)
                {
                    candidates = availableNodes;
                }

                var selectedNodeId = _distributor.SelectWorkerForJob(job, job.AllowedNodes, candidates);
                if (string.IsNullOrEmpty(selectedNodeId))
                {
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[System] Job {row.JobId} firing {row.FiringTime} 限定的节点（AllowedNodes={job.AllowedNodes}）没有可用的，保留到下次健康检查");
                    continue;
                }

                var consumeRetry = decision.Action == AssignmentRecoveryAction.Redispatch;
                if (await _distributor.TryRedispatchAsync(row, selectedNodeId, epoch, consumeRetry, decision.Reason, now))
                {
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[System] {(consumeRetry ? "重投" : "接管")} Job {row.JobId} firing {row.FiringTime} → {selectedNodeId}（retry={row.RetryCount + (consumeRetry ? 1 : 0)}/{maxRetries}，epoch={epoch}）：{decision.Reason}");
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[System] 回收 Job {row.JobId} firing {row.FiringTime} 的分配失败", ex);
            }
        }
    }

    /// <summary>
    /// 把"任务已删除"的台账行批量终态化：Failed + 耗尽重试预算 + 记录原因。
    /// </summary>
    /// <remarks>
    /// 关键是把 <c>RetryCount</c> 推到上限：只改 Status/CompletedAt 的话，恢复策略下一轮仍会认为
    /// 这些行"Failed 但还有重试预算"，再次标 Failed 并重复告警。分批更新避免一次 UPDATE 锁太多行。
    /// </remarks>
    private static async Task<int> ExpireOrphanAssignmentsAsync(
        ISqlSugarClient db,
        IReadOnlyList<JobAssignmentEntity> orphans,
        DateTime now,
        int maxRetries)
    {
        const int chunkSize = 500;
        var ids = orphans.Select(row => row.AssignmentId).ToList();
        var affected = 0;

        for (var offset = 0; offset < ids.Count; offset += chunkSize)
        {
            var chunk = ids.Skip(offset).Take(chunkSize).ToList();
            affected += await db.Updateable<JobAssignmentEntity>()
                .SetColumns(x => new JobAssignmentEntity
                {
                    Status = (int)AssignmentStatus.Failed,
                    RetryCount = maxRetries,
                    AssignmentError = "Job 已不存在（任务已删除）",
                    CompletedAt = now
                })
                .Where(x => chunk.Contains(x.AssignmentId))
                .ExecuteCommandAsync();
        }

        return affected;
    }

    private async Task StepDownAsync()
    {
        await _clusterNode.UpdateRoleAsync(NodeRole.Worker);
        DistributedContext.LeaderNodeId = string.Empty;
        DistributedContext.LeaderEpoch = 0;
        _healthCheckTimer?.Dispose();
        _healthCheckTimer = null;

        // Stop Worker executor if running
        _workerExecutor?.Stop();
        _workerExecutor?.Dispose();
        _workerExecutor = null;

        await BecomeWorkerAsync();
    }

    public override async Task StopAsync()
    {
        _isRunning = false;

        _electionTimer?.Dispose();
        _healthCheckTimer?.Dispose();

        // Stop Worker executor if running
        _workerExecutor?.Stop();
        _workerExecutor?.Dispose();

        // Stop Admin gRPC service
        if (_adminServiceHost != null)
        {
            await _adminServiceHost.StopAsync();
            _adminServiceHost.Dispose();
            _adminServiceHost = null;
        }

        // Stop gRPC server
        if (_clusterService != null)
        {
            await _clusterService.StopAsync();
        }

        if (_clusterNode.Role == NodeRole.Leader)
        {
            await _election.ReleaseLeadershipAsync(_clusterNode.NodeId);
        }

        DistributedContext.LeaderNodeId = string.Empty;
        DistributedContext.LeaderEpoch = 0;

        await base.StopAsync();
        LoggerManager.LogSystem(LogLevel.Information,"[System] Cluster engine stopped");
    }
}
