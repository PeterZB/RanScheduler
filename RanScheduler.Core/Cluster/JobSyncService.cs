using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Db;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using SqlSugar;

namespace RanScheduler.Core.Cluster
{
    /// <summary>
    /// Job 同步服务
    /// 用于 Worker 节点从数据库同步 Job 定义
    /// </summary>
    public class JobSyncService
    {
        private readonly ISqlSugarClient _db;
        private readonly DllFileManager _dllFileManager;
        private readonly string _nodeId;
        private DateTime _lastSyncTime = DateTime.MinValue;
        
        // 本地 Job 缓存
        private readonly ConcurrentDictionary<long, TimeJob> _localJobCache = new();

        public JobSyncService(ISqlSugarClient db, DllFileManager dllFileManager, string nodeId)
        {
            _db = db;
            _dllFileManager = dllFileManager;
            _nodeId = nodeId;
        }

        /// <summary>
        /// 本节点缓存里的任务钉选的程序集哈希：本地缓存回收时这些版本必须保留。
        /// </summary>
        /// <remarks>
        /// 未钉选（<c>JobAssemblyHash</c> 为 NULL）的任务执行时按"存储里的当前版本"取文件，
        /// 旧的缓存版本可以安全回收——真需要时会重新下载。
        /// </remarks>
        public IReadOnlySet<string> GetPinnedAssemblyHashes()
        {
            return _localJobCache.Values
                .Select(job => job.JobAssemblyHash)
                .Where(hash => !string.IsNullOrWhiteSpace(hash))
                .Select(hash => hash!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 全量同步（Worker 启动时调用）
        /// </summary>
        public async Task FullSyncAsync()
        {
            LoggerManager.LogSystem(LogLevel.Information,"[System] JobSync Starting Full Sync...");
            
            var jobs = await _db.Queryable<TimeJob>()
                .Where(x => x.JobStatus == 0)  // 0 = 正常状态
                .ToListAsync();

            foreach (var job in jobs)
            {
                await ProcessJobAsync(job);
            }

            _lastSyncTime = DateTime.UtcNow;
            LoggerManager.LogSystem(LogLevel.Information,$"[System] JobSync Full Sync Completed: {jobs.Count} Jobs");
        }

        /// <summary>
        /// 增量同步（定期调用）
        /// </summary>
        public async Task IncrementalSyncAsync()
        {
            // 先记录查询开始时间，确保查询期间的新变更不会被遗漏
            var syncStartTime = DateTime.UtcNow;
            
            var changes = await _db.Queryable<TimeJob>()
                .Where(x => x.UpdatedAt > _lastSyncTime && x.UpdatedAt <= syncStartTime)
                .ToListAsync();

            if (changes.Count == 0)
            {
                _lastSyncTime = syncStartTime;
                return;
            }

            LoggerManager.LogSystem(LogLevel.Information,$"[System] JobSync Incremental Sync: {changes.Count} Changes");

            foreach (var job in changes)
            {
                await ProcessJobAsync(job);
            }

            _lastSyncTime = syncStartTime;
        }

        /// <summary>
        /// 获取本地缓存的 Job
        /// </summary>
        public TimeJob GetJob(long jobId)
        {
            _localJobCache.TryGetValue(jobId, out var job);
            return job;
        }

        /// <summary>
        /// 缓存未命中时按 id 从数据库重载并重新预热：手工触发刚创建的任务时，
        /// Worker 的周期同步可能还没拿到它，不能因此把 firing 判失败。
        /// </summary>
        public async Task<TimeJob?> ReloadJobAsync(long jobId)
        {
            var job = await _db.Queryable<TimeJob>().FirstAsync(x => x.JobId == jobId);
            if (job == null)
            {
                _localJobCache.TryRemove(jobId, out _);
                return null;
            }

            await ProcessJobAsync(job);
            return _localJobCache.TryGetValue(jobId, out var cached) ? cached : null;
        }

        /// <summary>
        /// 获取所有可执行的 Job（排除 Memory 类型且不允许在此节点执行的）
        /// </summary>
        public List<TimeJob> GetExecutableJobs()
        {
            return _localJobCache.Values
                .Where(j => CanExecuteOnThisNode(j))
                .ToList();
        }

        /// <summary>
        /// 检查 Job 是否可以在当前节点执行。
        /// </summary>
        /// <param name="job">任务定义</param>
        /// <returns>是否允许在本节点执行</returns>
        public bool CanExecuteOnThisNode(TimeJob job)
        {
            // 与 Leader 派单使用同一套 AllowedNodes 语义
            return JobNodeEligibility.IsEligible(job.AllowedNodes, _nodeId);
        }

        private async Task ProcessJobAsync(TimeJob job)
        {
             // 如果任务已暂停/弃用/已执行，从本地缓存中移除
            if (job.JobStatus != 0)
            {
                _localJobCache.TryRemove(job.JobId, out _);
                LoggerManager.LogSystem(LogLevel.Information,$"[System] JobSync Job {job.JobId} removed from cache due to status {job.JobStatus}");
                return;
            }

            // 更新本地缓存
            _localJobCache[job.JobId] = job;

            // 如果是 Dll 类型，预加载 Dll 文件
            if (job.JobSourceType == JobType.Dll)
            {
                // 限定节点的任务只会派给允许执行的节点，其余节点下载了也用不上：
                // 按 AllowedNodes 过滤，避免同一份 Dll 在每个节点各存一份
                if (CanExecuteOnThisNode(job))
                {
                    await PreloadDllAsync(job);
                }
                else
                {
                    LoggerManager.LogSystem(LogLevel.Debug,$"[System] JobSync Skipping Dll preload for Job {job.JobId}: AllowedNodes excludes {_nodeId}");
                }
            }
        }

        private async Task PreloadDllAsync(TimeJob job)
        {
            if (string.IsNullOrEmpty(job.JobAddress))
            {
                LoggerManager.LogSystem(LogLevel.Warning,$"[System] JobSync Dll Job {job.JobId} has no assembly name");
                return;
            }

            try
            {
                // 本地文件按"远程存储给出的哈希"寻址：钉选了版本就找那个版本，实际文件哈希在下载时校验
                if (!await _dllFileManager.IsCachedAsync(job.JobAddress, job.JobAssemblyHash))
                {
                    LoggerManager.LogSystem(LogLevel.Information,$"[System] JobSync Preloading Dll for Job {job.JobId}: {job.JobAddress}");
                    await _dllFileManager.EnsureDllLoadedAsync(job.JobAddress, job.JobAssemblyHash);
                    LoggerManager.LogSystem(LogLevel.Information,$"[System] JobSync Successfully preloaded Dll for Job {job.JobId}");
                }
                else
                {
                    LoggerManager.LogSystem(LogLevel.Debug,$"[System] JobSync Dll for Job {job.JobId} already cached");
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"[System] JobSync Failed to preload Dll for Job {job.JobId}", ex);
            }
        }
    }
}
