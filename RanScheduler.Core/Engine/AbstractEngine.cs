using RanScheduler.Core.Config;
using RanScheduler.Core.Cron;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Migrations;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.PlugIn;
using RanScheduler.Core.RanTask;
using RanScheduler.Core.Trigger;
using RanScheduler.Core.Util;
using RanScheduler.Job;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    public class AbstractEngine : IEngine
    {
        public static AppConfig Config { get; set; } = new AppConfig();
        public readonly PluginManager Plugins = new PluginManager();
        public EngineRunMode RunMode { get; set; }

        /// <summary>
        /// 节点启动时检测到的外部语言运行时（Python/Java/Go），供 Admin 节点界面展示。
        /// 静态检测一次，避免每次状态查询都拉起版本命令。
        /// </summary>
        private static readonly IReadOnlyList<RuntimeInfo> RuntimeCapabilitiesDetected = RuntimeDetector.GetCached();

        public IReadOnlyList<RuntimeInfo> RuntimeCapabilities => RuntimeCapabilitiesDetected;

        /// <summary>
        /// 有到期任务时的扫描间隔。
        /// </summary>
        public TimeSpan BusyScanInterval { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        /// 无到期任务时的扫描间隔。
        /// </summary>
        public TimeSpan IdleScanInterval { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 扫描时向前读取任务的窗口。
        /// </summary>
        public TimeSpan ScanLookahead { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 触发点过期超过该窗口仍未执行，视为 misfire：跳过本次触发并留痕。
        /// </summary>
        public TimeSpan MisfireGrace { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 同时在途的触发数量上限，避免调度线程被慢任务拖住时无限堆积。
        /// </summary>
        public int MaxInFlightTriggers { get; set; } = 1000;

        /// <summary>
        /// 停机时等待循环与在途触发结束的上限。
        /// </summary>
        public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// 启动时是否自动补建表结构（Memory 模式不连数据库）。
        /// </summary>
        public bool AutoInitDatabase { get; set; } = true;

        /// <summary>
        /// 是否启动 Admin gRPC 服务；嵌入 Web 宿主时可以关闭，避免额外监听无认证端口。
        /// </summary>
        public bool EnableAdminService { get; set; } = true;

        // 队列元素携带本次认领的 occurrence（JobId, FiringTime）：触发实例是台账的唯一键
        private readonly ConcurrentQueue<(long JobId, long FiringTime)> _triggerQueue = new();
        private readonly ConcurrentDictionary<Task, byte> _inFlightTriggers = new ConcurrentDictionary<Task, byte>();

        public AbstractEngine(string filePath = "")
        {
            // Configuration loading can be added here if filePath is provided
            var detected = string.Join(", ", RuntimeCapabilities.Select(r =>
                r.Available ? $"{r.Name}={r.Version}" : $"{r.Name}=missing"));
            LoggerManager.LogSystem(LogLevel.Information, $"[System] Runtime detection: {detected}");
        }
        private TaskSupervisor? _taskSupervisor;

        /// <summary>
        /// 任务监管器：策略由配置的 <c>job</c> 段决定。
        /// 首次访问时才构建，因为派生类的构造函数在 base 之后才给 <see cref="Config"/> 赋值。
        /// </summary>
        public TaskSupervisor TaskSupervisor => _taskSupervisor ??= new TaskSupervisor(BuildSupervisionPolicy(Config));

        /// <summary>
        /// 把配置的 <c>job</c> 段翻译成监管策略。
        /// </summary>
        /// <param name="config">应用配置；空值或缺失的字段回落到内置默认值</param>
        /// <returns>监管策略</returns>
        private static SupervisionPolicy BuildSupervisionPolicy(AppConfig? config)
        {
            var job = config?.Job ?? new AppJobConfig();
            var retry = job.Retry ?? new AppJobRetryConfig();

            return new SupervisionPolicy
            {
                // 信号量容量必须为正：0 会让每个任务永远等待
                MaxConcurrency = job.MaxConcurrency > 0 ? job.MaxConcurrency : 1,
                DefaultTimeout = TimeSpan.FromSeconds(job.TimeOut > 0 ? job.TimeOut : 300),
                EnableDeadlockDetection = job.DeadLockDetection > 0,
                DeadlockThreshold = TimeSpan.FromSeconds(job.DeadLockDetection > 0 ? job.DeadLockDetection : 600),
                DefaultRetryPolicy = new RetryPolicy
                {
                    MaxRetryCount = retry.Retries,
                    RetryInterval = TimeSpan.FromSeconds(retry.Delay > 0 ? retry.Delay : 1),
                    UseExponentialBackoff = retry.ExponentialBackoff,
                },
            };
        }

        public IJobReader? JobReader { get; set; } 
        public TaskMetrics GetMetrics() 
        {
            return TaskSupervisor.GetMetrics();
        }
        public virtual void Start()
        {
            if (TaskSupervisor.IsShuttingDown)
            {
                throw new InvalidOperationException("Engine 已停机，不能重复启动：请创建新的引擎实例。");
            }

            if (AutoInitDatabase && RunMode != EngineRunMode.Memory)
            {
                try
                {
                    SchemaMigrator.MigrateFromFactory();
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error, "[System] Database bootstrap failed", ex);
                }
            }

            // 扫描循环只负责判定与入队，派发循环负责执行：慢任务不再阻塞调度判定
            TaskSupervisor.SubmitLoopTask(RunTriggerDispatchLoopAsync, "TriggerTask");
            TaskSupervisor.SubmitLoopTask(RunSchedulerScanLoopAsync, "ScheduleTask");

            // 历史数据保留：内存模式没有数据库，不挂这个循环
            if (RunMode != EngineRunMode.Memory)
            {
                TaskSupervisor.SubmitLoopTask(RunRetentionLoopAsync, "RetentionTask");
            }
        }

        /// <summary>
        /// 按 <c>job.assignment_retention_days</c> / <c>job.log_retention_days</c> 分批删除历史行。
        /// </summary>
        /// <remarks>
        /// 分布式模式只让 Leader 跑：多个节点同时 DELETE 会互相抢锁，结果却完全相同。
        /// 单机模式照常跑；内存模式在启动时就不挂这个循环。
        /// </remarks>
        private async Task RunRetentionLoopAsync(CancellationToken ct)
        {
            if (RunMode == EngineRunMode.Distributed && !DistributedContext.IsLeader)
            {
                return;
            }

            var job = Config.Job ?? new AppJobConfig();
            var interval = TimeSpan.FromHours(Math.Max(1, job.CleanupIntervalHours));

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    RunRetentionOnce(job);
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Warning, "[Retention] cleanup failed", ex);
                }

                await Task.Delay(interval, ct).ConfigureAwait(false);
            }
        }

        private static void RunRetentionOnce(AppJobConfig job)
        {
            if (string.IsNullOrEmpty(DbFactory.ConnectionString))
            {
                return;
            }

            using var db = DbFactory.GetClient();
            if (db == null)
            {
                return;
            }

            var now = DateTime.UtcNow;

            if (job.AssignmentRetentionDays > 0)
            {
                var deleted = DbRetention.CleanupAssignments(
                    db, now.AddDays(-job.AssignmentRetentionDays), job.CleanupBatchSize);
                if (deleted > 0)
                {
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[Retention] removed {deleted} finished job_assignments older than {job.AssignmentRetentionDays} days");
                }
            }

            if (job.LogRetentionDays > 0)
            {
                var deleted = DbRetention.CleanupLogs(
                    db, now.AddDays(-job.LogRetentionDays), job.CleanupBatchSize);
                if (deleted > 0)
                {
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[Retention] removed {deleted} scheduler_logs rows older than {job.LogRetentionDays} days");
                }
            }
        }

        public virtual async Task StopAsync()
        {
            var loopsStopped = await TaskSupervisor.StopAllSystemLoopsAsync(StopTimeout).ConfigureAwait(false);
            var triggersDrained = await DrainInFlightTriggersAsync(StopTimeout).ConfigureAwait(false);

            if (!loopsStopped || !triggersDrained)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Engine stop incomplete: loopsStopped={loopsStopped}, triggersDrained={triggersDrained}");
            }
        }

        /// <summary>
        /// 调度扫描循环：读取到期任务、原子推进 next-fire 后入队，自身不做任务执行。
        /// </summary>
        private async Task RunSchedulerScanLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var dueCount = 0;
                long nextDueMs = 0;
                try
                {
                    (dueCount, nextDueMs) = ScanDueJobs();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error, "[System] Job scan failed", ex);
                }

                try
                {
                    var delay = dueCount > 0 ? BusyScanInterval : IdleScanInterval;
                    if (dueCount == 0 && nextDueMs > 0)
                    {
                        var untilDue = nextDueMs - DateTimeOffset.UtcNow.GetMiliSeconds();
                        if (untilDue > 0 && untilDue < delay.TotalMilliseconds)
                        {
                            delay = TimeSpan.FromMilliseconds(Math.Max(20, untilDue));
                        }
                    }

                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// 派发循环：消费触发队列，与调度扫描解耦，单个慢任务不影响下一轮判定。
        /// </summary>
        private async Task RunTriggerDispatchLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_inFlightTriggers.Count >= MaxInFlightTriggers)
                    {
                        await Task.Delay(50, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (!_triggerQueue.TryDequeue(out var trigger))
                    {
                        await Task.Delay(200, ct).ConfigureAwait(false);
                        continue;
                    }

                    var dispatch = TriggerJobAsync(trigger.JobId, trigger.FiringTime);
                    _inFlightTriggers.TryAdd(dispatch, 0);
                    _ = dispatch.ContinueWith(
                        t => _inFlightTriggers.TryRemove(t, out _),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task TriggerJobAsync(long jobId, long firingTime)
        {
            try
            {
                await InternalJobTrigger.Trigger(jobId, firingTime, TaskSupervisor).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 停机取消：任务体已按取消处理
            }
            catch (Exception ex)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[System] Trigger failed for job {jobId}: {ex.Message}", jobId, ex);
            }
        }

        private async Task<bool> DrainInFlightTriggersAsync(TimeSpan timeout)
        {
            var pending = _inFlightTriggers.Keys.Where(t => !t.IsCompleted).ToArray();
            if (pending.Length == 0)
            {
                return true;
            }

            using var budgetCts = new CancellationTokenSource();
            var all = Task.WhenAll(pending);
            var finished = await Task.WhenAny(all, Task.Delay(timeout, budgetCts.Token)).ConfigureAwait(false);
            budgetCts.Cancel();

            if (finished != all)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] {pending.Count(t => !t.IsCompleted)} trigger(s) still running after {timeout.TotalSeconds}s");
                return false;
            }

            try
            {
                await all.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 单个触发的失败已在其内部记录，这里只汇总日志
                LoggerManager.LogSystem(LogLevel.Warning, $"[System] Some triggers ended with errors: {ex.Message}");
            }

            return true;
        }

        /// <summary>
        /// 扫描一次到期任务并逐个入队。
        /// </summary>
        /// <returns>本次判定为到期的任务数量</returns>
        private (int DueCount, long NextDueMs) ScanDueJobs()
        {
            long start = DateTimeOffset.UtcNow.GetMiliSeconds();
            long horizon = start + (long)ScanLookahead.TotalMilliseconds;

            var jobs = new List<IJob>();

            // 只有 Single 模式或分布式 Leader 读取并推进数据库任务
            var canScheduleDbJobs = RunMode is EngineRunMode.SingleDb
                || (RunMode is EngineRunMode.Distributed && DistributedContext.IsLeader);
            if (canScheduleDbJobs && JobReader is not null)
            {
                jobs.AddRange(JobReader.ReadJobs(1000, horizon));
            }

            // 所有节点都调度本地 Memory Jobs
            jobs.AddRange(EngineContext.JobData.Values
                .Where(j => j.JobSourceType == JobType.Memory && j.NextTriggerTime > 0 && j.NextTriggerTime <= horizon && j.JobStatus == 0)
                .Take(1000));

            var dueCount = 0;
            long nextDueMs = 0;
            var advancedJobs = new List<TimeJob>();
            foreach (var job in jobs)
            {
                try
                {
                    // 预读窗口内尚未到期的任务：记下最早触发时刻，循环据此精确入睡，
                    // 否则按 5 秒空闲间隔睡过去，10 秒任务会晚 0-5 秒才执行
                    if (job.NextTriggerTime > start
                        && (nextDueMs == 0 || job.NextTriggerTime < nextDueMs))
                    {
                        nextDueMs = job.NextTriggerTime;
                    }
                    var outcome = ScheduleJob(job, start);
                    if (outcome == ScheduleOutcome.Triggered)
                    {
                        dueCount++;
                    }

                    // 只有推进过 next-fire 的行需要回写：未到期的行（含已执行完的一次性任务）不产生数据库写入
                    if (outcome != ScheduleOutcome.Unchanged
                        && job.JobSourceType != JobType.Memory
                        && job is TimeJob timeJob)
                    {
                        advancedJobs.Add(timeJob);
                    }
                }
                catch (Exception ex)
                {
                    LoggerManager.LogJob(LogLevel.Error, $"[System] Failed to schedule job {job.JobId}: {ex.Message}", job.JobId, ex);
                }
            }

            // update job in db (Single mode or Distributed mode as Leader) - exclude Memory Jobs
            if (advancedJobs.Count > 0 && canScheduleDbJobs)
            {
                try 
                {
                    DbSync.UpdateJobSync(advancedJobs);
                    LoggerManager.LogSystem(LogLevel.Information,$"[System] Updated {advancedJobs.Count} jobs to DB");
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] DbSync.UpdateJob failed: {ex.Message}", ex);
                }
            }

            return (dueCount, nextDueMs);
        }

        /// <summary>
        /// 一次判定的结果：是否推进了 next-fire，以及是否入队。
        /// </summary>
        private enum ScheduleOutcome
        {
            /// <summary>未到期或不可运行：调度时间没有变化，不需要回写。</summary>
            Unchanged,

            /// <summary>已入队触发。</summary>
            Triggered,

            /// <summary>错过宽限期：跳过本次触发并推进到下一次。</summary>
            Misfired
        }

        /// <summary>
        /// 判定单个任务：到期则推进 next-fire 并入队；超出宽限期的触发点按 misfire 跳过并留痕。
        /// </summary>
        /// <param name="job">待判定任务</param>
        /// <param name="nowMs">当前时间（毫秒时间戳）</param>
        /// <returns>本次判定结果</returns>
        private ScheduleOutcome ScheduleJob(IJob job, long nowMs)
        {
            if (job.JobStatus != 0)
            {
                return ScheduleOutcome.Unchanged;
            }

            long next = job.NextTriggerTime;
            if (next <= 0 || next > nowMs + (long)ScanLookahead.TotalMilliseconds)
            {
                return ScheduleOutcome.Unchanged;
            }

            if (next + (long)MisfireGrace.TotalMilliseconds < nowMs)
            {
                var missedAt = TimeExtensions.MiliSecondsToDateTimeOffset(next);
                var misfirePolicy = (job as TimeJob)?.JobMisfirePolicy ?? 0;
                job.RefreshNext(DateTimeOffset.UtcNow);

                if (misfirePolicy == 1)
                {
                    _triggerQueue.Enqueue((job.JobId, nowMs));
                    LoggerManager.LogJob(LogLevel.Warning,
                        $"[System] Job {job.JobId} misfired at {missedAt:O}; policy=fire-once, running a catch-up firing now", job.JobId);
                    return ScheduleOutcome.Triggered;
                }

                LoggerManager.LogJob(LogLevel.Warning,
                    $"[System] Job {job.JobId} misfired: due at {missedAt:O}, skipped to {job.NextTriggerTime}", job.JobId);
                return ScheduleOutcome.Misfired;
            }

            if (next > nowMs)
            {
                // 处于预读窗口内但尚未到期：下一轮扫描再判定
                return ScheduleOutcome.Unchanged;
            }

            // 先推进 next-fire 再入队：同一 occurrence 只会入队一次，入队元素带上被认领的触发时刻
            job.RefreshNext(DateTimeOffset.UtcNow);
            _triggerQueue.Enqueue((job.JobId, next));
            return ScheduleOutcome.Triggered;
        }

        /// <summary>
        /// 添加任务：先校验 cron 并补齐首次触发时刻，再写入内存或数据库。
        /// </summary>
        /// <param name="job">待添加的任务</param>
        /// <exception cref="ArgumentException">cron 为空或无法解析：坏表达式一旦入库就永远不会触发</exception>
        public async Task AddJob(IJob job)
        {
            if (string.IsNullOrWhiteSpace(job.JobCron) || !CronExpression.IsValidExpression(job.JobCron))
            {
                throw new ArgumentException(
                    $"Job {job.JobId} ({job.JobName}) has an invalid cron expression '{job.JobCron}'.", nameof(job));
            }

            // NextTriggerTime 为 0 的任务永远不会到期：调用方没给触发时刻时按 cron 算一个
            if (job.NextTriggerTime <= 0)
            {
                job.RefreshNext(DateTimeOffset.UtcNow);
            }

            // 内存来源的 Job 始终只写入 EngineContext，不写入数据库
            if (job.JobSourceType == JobType.Memory)
            {
                if (!EngineContext.AddJob(job))
                {
                    LoggerManager.LogSystem(LogLevel.Error,
                        $"[System] AddJob: memory job (ID={job.JobId}) rejected, EngineContext is full (100).");
                }
                return;
            }
            
            // Memory模式下只处理内存来源的Job，其他模式则通过DbSync处理TimeJob类型的Job
            if (this.RunMode == (int)EngineRunMode.Memory) 
            {
                LoggerManager.LogSystem(LogLevel.Error,$"[System] Memory模式下只处理内存来源的Job，job (ID={job.JobId}) 是非内存来源的Job，无法添加。");
            }
            else
            {
                if (job is TimeJob timeJob)
                {
                    try
                    {
                        await DbSync.AddJob(timeJob);
                    }
                    catch (SqlSugar.SqlSugarException ex)
                    {
                        LoggerManager.LogSystem(LogLevel.Error,$"[System] AddJob: job (ID={job.JobId}) failed! {ex.ToString()}" ,ex);
                    }
                }
                else
                {
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] AddJob: job (ID={job.JobId}) is not a TimeJob, cannot add to DbSync. ");
                }
            }
        }
        public async Task RemoveJob(IJob job) {

            if (this.RunMode == (int)EngineRunMode.Memory && job.JobSourceType == JobType.Memory)
            {
                EngineContext.RemoveJob(job);
            }
            else 
            {
                if (job is TimeJob timeJob)
                {
                    try
                    {
                        await DbSync.RemoveJob(job.JobId);
                    }
                    catch (Exception ex)
                    {
                        LoggerManager.LogSystem(LogLevel.Error,$"[System] RemoveJob: job (ID={job.JobId}) failed! {ex.ToString()}" ,ex);
                    }
                    
                }
                else
                {  
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] RemoveJob: job (ID={job.JobId}) is not a TimeJob, cannot remove from DbSync.");
                }

            }
        }
        public async Task RemoveJob(long jobId)
        {
            if (this.RunMode == (int)EngineRunMode.Memory)
            {
                EngineContext.RemoveJob(jobId);
            }
            else
            {
                try
                {
                    await DbSync.RemoveJob(jobId);
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] RemoveJob: job (ID={jobId}) failed! {ex.ToString()}" ,ex);
                }

            }
        }
        public async Task UpdateJob(IJob job)
        {
            if (this.RunMode == (int)EngineRunMode.Memory) 
            {
                EngineContext.UpdateJob(job);
            }
            else
            {
                if (job is TimeJob timeJob)
                {
                    try
                    {
                        await DbSync.UpdateJob(timeJob);
                    }
                    catch (Exception ex)
                    {
                        LoggerManager.LogSystem(LogLevel.Error,$"[System] UpdateJob: job (ID={job.JobId}) failed! {ex.ToString()}" ,ex);
                    }
                }
                else
                {
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] UpdateJob: job (ID={job.JobId}) is not a TimeJob, cannot update in DbSync.");
                }
            }
        }
    }
}
