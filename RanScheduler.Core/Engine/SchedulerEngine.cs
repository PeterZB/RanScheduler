using RanScheduler.Core.Admin;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Db.Migrations;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.Log.Provider;
using RanScheduler.Core.PlugIn;
using RanScheduler.Core.RanTask.Collector;
using RanScheduler.Core.RanTask.Plugin;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    public class SchedulerEngine : AbstractEngine
    {
        private AdminServiceHost? _adminServiceHost;

        /// <summary>单机模式下本节点的 id / 地址（cluster_nodes 里的一行）。</summary>
        private string? _singleNodeId;
        private string? _singleNodeAddress;

        [Obsolete("Use SchedulerEngine(AppConfig config) instead")]
        public SchedulerEngine(string filePath = "") : base()
        {
            BuildPlugin();
            LoadConfiguration(filePath);
            JobReader = Config.Mode == (int)EngineRunMode.Memory ? new MemoryJobReader() : new DbJobReader();
        }
        
        public SchedulerEngine(AppConfig config) : base()
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            
            this.RunMode = (EngineRunMode)Config.Mode;
            DbFactory.ConnectionString = Config.Db.ConnStr;
            DbFactory.DatabaseType = Config.Db.Type;
            
            BuildPlugin();
            JobReader = Config.Mode == (int)EngineRunMode.Memory ? new MemoryJobReader() : new DbJobReader();
            
            LoggerManager.LogSystem(LogLevel.Information,"SchedulerEngine initialized with pre-loaded config");
        }
        public void LoadConfiguration(string filePath = "")
        {
            try
            {
                var configPath = string.IsNullOrEmpty(filePath) ? "schedule.yaml" : filePath;
                var config = ConfigurationLoader.LoadConfiguration(configPath);
                
                Config = config;
                LoggerManager.LogSystem(LogLevel.Information,"Configuration loaded and validated successfully");
                
                this.RunMode = (EngineRunMode)Config.Mode;
                DbFactory.ConnectionString = Config.Db.ConnStr;
                DbFactory.DatabaseType = Config.Db.Type;
            }
            catch (ConfigurationException ex)
            {
                
                LoggerManager.LogSystem(LogLevel.Error,"Configuration validation failed: " + ex.Message);
                throw;
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,"Unexpected error while loading configuration: " + ex.Message);
                throw;
            }
        }
        public void DbFirstInit()
        {
            if (this.RunMode == EngineRunMode.Memory) return;
            SchemaMigrator.MigrateFromFactory();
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
            base.Start();

            StartSingleNodePresence();

            // Start Admin gRPC service for CLI management
            if (EnableAdminService)
            {
                try
                {
                    var nodeAddress = Config.Cluster?.NodeAddress ?? "localhost:5000";
                    var nodeId = Config.Cluster?.NodeId ?? Config.NodeName;
                    _adminServiceHost = new AdminServiceHost(nodeAddress, this, DbFactory.GetClient(), nodeId);
                    _adminServiceHost.Start();
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error, $"[System] Failed to start Admin service: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 单机模式把自己登记进 cluster_nodes 并持续心跳。
        /// </summary>
        /// <remarks>
        /// 这张表原先只有分布式模式在写：单机引擎从不登记，于是"集群管理"里永远是历史行、
        /// 仪表盘的"在线节点"恒为 0——哪怕这个节点此刻正在跑任务。单机节点按 Leader 登记，
        /// 心跳 10 秒一次（WebAPI 判定在线的窗口是 5 分钟），停止时置为 Offline。
        /// </remarks>
        private void StartSingleNodePresence()
        {
            if (RunMode != EngineRunMode.SingleDb)
            {
                return;
            }

            _singleNodeId = Config.Cluster?.NodeId;
            if (string.IsNullOrWhiteSpace(_singleNodeId))
            {
                _singleNodeId = string.IsNullOrWhiteSpace(Config.NodeName) ? "single-node" : Config.NodeName;
            }

            _singleNodeAddress = string.IsNullOrWhiteSpace(Config.Cluster?.NodeAddress)
                ? "localhost:5001"
                : Config.Cluster!.NodeAddress;

            try
            {
                UpsertSingleNodeAsync(NodeStatus.Online).GetAwaiter().GetResult();
                TaskSupervisor.SubmitLoopTask(SingleNodeHeartbeatLoopAsync, "NodeHeartbeat");
            }
            catch (Exception ex)
            {
                // 登记失败不影响调度：历史/监控少一行，总比引擎起不来强
                LoggerManager.LogSystem(LogLevel.Warning,
                    "[System] Could not register this node in cluster_nodes; cluster view will not show it", ex);
            }
        }

        private async Task SingleNodeHeartbeatLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await UpsertSingleNodeAsync(NodeStatus.Online);
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Warning, "[System] Single-node heartbeat failed", ex);
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// 写本节点的行：已存在只更新心跳/状态，不存在才插入。
        /// </summary>
        /// <remarks>
        /// 不能用 Storageable 一把梭：它会把 created_at 一起改掉，注册时间就变成每次重启的时刻。
        /// </remarks>
        private async Task UpsertSingleNodeAsync(NodeStatus status, int? taskCount = null)
        {
            var nodeId = _singleNodeId;
            var address = _singleNodeAddress;
            if (string.IsNullOrEmpty(nodeId) || string.IsNullOrEmpty(address))
            {
                return;
            }

            using var db = DbFactory.GetClient();
            if (db == null)
            {
                return;
            }

            var now = DateTime.UtcNow;
            var running = taskCount ?? SafeRunningTasks();

            var affected = await db.Updateable<ClusterNodeEntity>()
                .SetColumns(x => new ClusterNodeEntity
                {
                    NodeAddress = address,
                    NodeRole = (int)NodeRole.Leader,
                    Status = (int)status,
                    LastHeartbeat = now,
                    TaskCount = running,
                    UpdatedAt = now
                })
                .Where(x => x.NodeId == nodeId)
                .ExecuteCommandAsync();

            if (affected > 0)
            {
                return;
            }

            await db.Insertable(new ClusterNodeEntity
            {
                NodeId = nodeId,
                NodeAddress = address,
                NodeRole = (int)NodeRole.Leader,
                Status = (int)status,
                LastHeartbeat = now,
                TaskCount = running,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync();
        }

        /// <summary>运行中的任务数：停止阶段 supervisor 可能已经收尾，取不到就按 0 算。</summary>
        private int SafeRunningTasks()
        {
            try
            {
                return TaskSupervisor.GetMetrics().RunningTasks;
            }
            catch
            {
                return 0;
            }
        }

        public override async Task StopAsync()
        {
            await base.StopAsync();

            // 心跳循环已随 base.StopAsync 停下，这里把节点标成离线，仪表盘立刻归零而不是等 5 分钟
            try
            {
                await UpsertSingleNodeAsync(NodeStatus.Offline, 0);
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning, "[System] Could not mark single node offline", ex);
            }

            if (_adminServiceHost != null)
            {
                await _adminServiceHost.StopAsync();
                _adminServiceHost.Dispose();
                _adminServiceHost = null;
            }
        }
    }
}
