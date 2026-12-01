using RanScheduler.Core.Cluster;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Db;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Log;
using RanScheduler.Core.Notifications;
using RanScheduler.Core.RanTask;
using RanScheduler.Job;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public class JobExecutorDispatcher
    {
        /// <summary>
        /// 统一的 Job 执行管线。被 Trigger（Single 模式）和 WorkerExecutor（Distributed 模式）共用。
        /// </summary>
        public JobExecutorDispatcher() { }
        /// <summary>
        /// 统一的 Job 执行管线：按 Job 定义的 JobRetry 驱动重试，超时或停机取消后不再重试。
        /// </summary>
        /// <param name="jobId">Job ID</param>
        /// <param name="supervisor">TaskSupervisor（用于 retry/timeout/并发）</param>
        /// <param name="db">数据库客户端（Worker/Leader 共用）</param>
        /// <param name="jobSyncService">Worker 的 JobSyncService，null 表示 Leader/Single 模式</param>
        /// <param name="dllFileManager">Worker 的 DllFileManager，null 表示 Leader/Single 模式</param>
        /// <summary>当前正在执行的 Job 数（Admin 状态里的 RunningJobs）。</summary>
        private static int _runningJobs;

        public static int RunningJobs => Volatile.Read(ref _runningJobs);

        /// <summary>本进程执行过的不同 Job 数（Admin 状态的 Jobs run/all 第一项）。</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, byte> _executedJobIds = new();

        public static int ExecutedJobs => _executedJobIds.Count;

        /// <summary>累计执行次数（本进程自启动；Admin 的 SystemMetrics.TotalExecutions）。</summary>
        private static long _totalExecutions;

        public static long TotalExecutions => Interlocked.Read(ref _totalExecutions);

        /// <param name="nodeId">当前节点 ID（用于日志）</param>
        /// <returns></returns>
        public async Task<JobExecuteResult> ExecuteAsync(
            long jobId,
            TaskSupervisor supervisor,
            JobSyncService? jobSyncService,
            DllFileManager? dllFileManager,
            string nodeId)
        {
            Interlocked.Increment(ref _runningJobs);
            try
            {
                _executedJobIds.TryAdd(jobId, 0);
                return await ExecuteCoreAsync(jobId, supervisor, jobSyncService, dllFileManager, nodeId)
                    .ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _runningJobs);
                // 每次进入执行管线记一次：Admin 的 TotalExecutions 之前硬编码为 0，
                // 监控面板因此永远显示 "Total Executions: 0"。
                Interlocked.Increment(ref _totalExecutions);
            }
        }

        private async Task<JobExecuteResult> ExecuteCoreAsync(
            long jobId,
            TaskSupervisor supervisor,
            JobSyncService? jobSyncService,
            DllFileManager? dllFileManager,
            string nodeId)
        {
            // ── 1. 加载 Job（优先本地内存，找不到再查 DB）──
            IJob? readyJob = null;
            bool isExist = false;

            // 先查本地 EngineContext（Memory Job 或测试用的 MockJob）
            isExist = EngineContext.JobData.TryGetValue(jobId.ToString(), out readyJob);

            // 本地没有且非纯 Memory 模式，再查数据库
            if (!isExist && SchedulerEngine.Config.Mode != (int)EngineRunMode.Memory)
            {
                using var scopedDb = DbFactory.GetClient();
                if (scopedDb != null)
                {
                    readyJob = await scopedDb.Queryable<TimeJob>().Where(j => j.JobId == jobId).FirstAsync();
                    isExist = readyJob != null;
                }
            }

            if (!isExist || readyJob == null)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[Job] Job with ID {jobId} not found.", jobId);
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = $"Job {jobId} not found"
                };
            }

            // ── 2. 状态检查（1=暂停 2=停用 3=已执行）──
            if (readyJob.JobStatus == 1)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[Job] Job with ID {jobId} suspend.", jobId);
                return new JobExecuteResult { IsSuccess = false, ExecuteLog = "Job suspended" };
            }
            if (readyJob.JobStatus == 2)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[Job] Job with ID {jobId} not useful.", jobId);
                return new JobExecuteResult { IsSuccess = false, ExecuteLog = "Job not useful" };
            }
            if (readyJob.JobStatus == 3)
            {
                // 只运行一次的任务，已经运行过了
                return new JobExecuteResult { IsSuccess = false, ExecuteLog = "Once task already executed" };
            }

            // ── 3. 重试由本方法显式驱动：次数取自 Job 定义，0 表示不重试 ──
            var maxRetries = Math.Max(0, readyJob.JobRetry);
            var retryInterval = supervisor.GetPolicy().DefaultRetryPolicy.RetryInterval;
            // 传给监管器的策略不重试，避免与这里的显式重试叠加
            var noRetryPolicy = new RetryPolicy { MaxRetryCount = 0 };

            JobExecuteResult? result = null;
            for (int attempt = 1; ; attempt++)
            {
                var outcome = await RunAttemptAsync(readyJob, jobId, supervisor, dllFileManager, attempt, noRetryPolicy)
                    .ConfigureAwait(false);
                result = outcome.Result;

                if (result.IsSuccess)
                {
                    break;
                }

                if (outcome.Abandoned)
                {
                    LoggerManager.LogJob(LogLevel.Warning,
                        $"[Job] Job {jobId} attempt {attempt} was abandoned (still running), retry skipped.", jobId);
                    break;
                }

                if (attempt > maxRetries)
                {
                    if (maxRetries > 0)
                    {
                        LoggerManager.LogJob(LogLevel.Error,
                            $"[Job] Job {jobId} failed after {attempt} attempt(s) (JobRetry={maxRetries}).", jobId);
                    }
                    break;
                }

                LoggerManager.LogJob(LogLevel.Warning,
                    $"[Job] Job {jobId} attempt {attempt}/{maxRetries + 1} failed, retrying in {retryInterval.TotalSeconds}s.", jobId);

                try
                {
                    await Task.Delay(retryInterval, supervisor.ShutdownToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 停机取消：保留最后一次失败结果，不再重试
                    break;
                }
            }

            // ── 4. Once 任务：持久化 JobStatus = 3 到数据库 ──
            if (!result.IsSuccess && readyJob is TimeJob failedJob)
            {
                await FailureNotifier.NotifyFailureAsync(failedJob, result.ExecuteLog ?? string.Empty, maxRetries + 1).ConfigureAwait(false);
            }

            if (readyJob.JobRunType == RunType.Once && result.IsSuccess)
            {
                readyJob.JobStatus = 3;
                if (readyJob is TimeJob timeJob)
                {
                    try
                    {
                        using var persistDb = DbFactory.GetClient();
                        if (persistDb != null) 
                        {
                            await persistDb.Updateable<TimeJob>()
                            .SetColumns(x => new TimeJob { JobStatus = 3 })
                            .Where(x => x.JobId == jobId)
                            .ExecuteCommandAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        LoggerManager.LogJob(LogLevel.Error,
                            $"Failed to persist Once job status to 3: {ex.Message}", jobId, ex);
                    }
                }
            }

            // ── 5. 最终日志 ──
            LoggerManager.LogJob(LogLevel.Information,
                $"[Job] Job {jobId} Execute {result.IsSuccess} Log: {result.ExecuteLog}", jobId);

            return result;
        }

        /// <summary>
        /// 执行一次尝试，并把"监管超时/取消"与"执行失败"区分开。
        /// </summary>
        private async Task<JobAttempt> RunAttemptAsync(
            IJob readyJob,
            long jobId,
            TaskSupervisor supervisor,
            DllFileManager? dllFileManager,
            int attempt,
            RetryPolicy noRetryPolicy)
        {
            try
            {
                var timeout = readyJob is TimeJob timedJob && timedJob.JobTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(timedJob.JobTimeoutSeconds)
                    : (TimeSpan?)null;

                var supervisedResult = await supervisor.SubmitAsync<JobExecuteResult>(
                    ct => ExecuteBodyAsync(readyJob, jobId, dllFileManager, attempt, ct),
                    $"{readyJob.JobName}",
                    timeout,
                    noRetryPolicy).ConfigureAwait(false);

                return new JobAttempt(supervisedResult.Result, supervisedResult.BodyStillRunning);
            }
            catch (TimeoutException ex)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[Job] Job {jobId} attempt {attempt} timed out: {ex.Message}", jobId, ex);
                return new JobAttempt(new JobExecuteResult { IsSuccess = false, ExecuteLog = ex.Message }, true);
            }
            catch (OperationCanceledException ex)
            {
                LoggerManager.LogJob(LogLevel.Warning, $"[Job] Job {jobId} attempt {attempt} cancelled: {ex.Message}", jobId);
                return new JobAttempt(new JobExecuteResult { IsSuccess = false, ExecuteLog = ex.Message }, true);
            }
            catch (Exception ex)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[Job] Job {jobId} attempt {attempt} failed: {ex.Message}", jobId, ex);
                return new JobAttempt(new JobExecuteResult { IsSuccess = false, ExecuteLog = ex.Message }, false);
            }
        }

        /// <summary>
        /// 任务体：按 Job 来源分派执行方式；异常与失败结果都上抛给重试判定。
        /// </summary>
        private async Task<JobExecuteResult> ExecuteBodyAsync(
            IJob readyJob,
            long jobId,
            DllFileManager? dllFileManager,
            int attempt,
            CancellationToken ct)
        {
            LoggerManager.LogJob(LogLevel.Information,
                $"[Job] Job {jobId} attempt {attempt} started at {DateTime.Now}", jobId);

            JobExecuteResult result;

            // 1a. Memory Job（本地 Func 委托）
            if (readyJob.JobSourceType == JobType.Memory && readyJob.Func != null)
            {
                ct.ThrowIfCancellationRequested();
                if (readyJob is TimeJob memoryJob)
                {
                    // 让任务体通过 context 观察本次执行的取消令牌
                    memoryJob.ExecutionContext.CancellationToken = ct;
                }
                result = readyJob.Execute();
            }
            // 1b. Http Job
            else if (readyJob.JobSourceType == JobType.Http)
            {
                using var httpDb = DbFactory.GetClient();
                var httpExecutor = new HttpJobExecutor(httpDb);
                result = await httpExecutor.ExecuteAsync((TimeJob)readyJob, ct);
            }
            // 1b2. External process Job（Python / Go / Java）
            else if (readyJob is TimeJob externalJob
                     && readyJob.JobSourceType is JobType.PythonScript or JobType.Go or JobType.Java)
            {
                result = await ExternalJobExecutor.ExecuteAsync(externalJob, ct);
            }
            // 1c. Dll Job（Worker 通过 DllFileManager 加载）
            else if (readyJob.JobSourceType == JobType.Dll && dllFileManager != null)
            {
                result = await ExecuteDllJobAsync((TimeJob)readyJob, dllFileManager, ct);
            }
            // 1d. 反射执行（Dll/Script，Single 模式或 Worker 本地已有 DLL）
            else if (!string.IsNullOrEmpty(readyJob.JobAddress) && !string.IsNullOrEmpty(readyJob.JobFuncName))
            {
                IJobExecuteContext context = new BaseJobExecuteContext(
                    readyJob.JobId,
                    readyJob.JobName,
                    readyJob.JobRetry,
                    readyJob.JobCron,
                    ct);
                result = AssemblyJobExecutor.ExecuteMethodWithCache(
                    readyJob.JobAddress, readyJob.JobFuncName, context, (readyJob as TimeJob)?.JobAssemblyHash);
            }
            else
            {
                throw new InvalidOperationException(
                    $"Job {jobId} cannot be executed: no valid execution method found");
            }

            LoggerManager.LogJob(LogLevel.Information,
                $"[Job] Job {jobId} attempt {attempt} completed at {DateTime.Now}", jobId);

            return result;
        }

        /// <summary>
        /// Worker 模式：通过 DllFileManager 下载并执行 DLL 中的方法。
        /// </summary>
        /// <remarks>
        /// 任务钉选了版本（<see cref="TimeJob.JobAssemblyHash"/>）时按那个哈希取文件：
        /// 存储里后来传了新版本也不会改变这条任务的行为。
        /// </remarks>
        private async Task<JobExecuteResult> ExecuteDllJobAsync(TimeJob job, DllFileManager dllFileManager, CancellationToken ct)
        {
            JobOutputCapture.CaptureScope? capture = null;
            try
            {
                var assembly = await dllFileManager.EnsureDllLoadedAsync(job.JobAddress, job.JobAssemblyHash);

                var parts = job.JobFuncName.Split(new[] { "::" }, StringSplitOptions.None);
                if (parts.Length != 2)
                {
                    throw new ArgumentException(
                        $"Invalid JobFuncName format: {job.JobFuncName}. Expected: Namespace.TypeName::MethodName");
                }

                var typeName = parts[0];
                var methodName = parts[1];

                var type = assembly.GetType(typeName);
                if (type == null)
                    throw new TypeLoadException($"Type {typeName} not found in assembly {job.JobAddress}");

                var method = type.GetMethod(methodName);
                if (method == null)
                    throw new MissingMethodException($"Method {methodName} not found in type {typeName}");

                var instance = Activator.CreateInstance(type);
                var context = new BaseJobExecuteContext(job.JobId, job.JobName, job.JobRetry, job.JobCron, ct);

                // 只捕获插件方法体：DllManager 的加载日志属于引擎日志，不应混进 Job 输出。
                capture = JobOutputCapture.Begin(job.JobId);
                var result = method.Invoke(instance, new object[] { context });

                if (result is JobExecuteResult jobResult)
                    return jobResult;

                return new JobExecuteResult
                {
                    IsSuccess = true,
                    ExecuteLog = $"Executed {typeName}.{methodName}",
                    ExecuteResult = result
                };
            }
            catch (Exception ex)
            {
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = $"Dll execution failed: {ex.Message}",
                    ExecuteResult = null
                };
            }
            finally
            {
                // 先恢复 Console，再写日志，避免把日志本身再次捕获。
                if (capture != null)
                {
                    capture.Dispose();
                    JobOutputCapture.LogCaptured(job.JobId, capture);
                }
            }
        }

        /// <summary>
        /// 一次执行尝试的结果：Abandoned 表示监管方已放弃等待而任务体仍在运行。
        /// </summary>
        private readonly record struct JobAttempt(JobExecuteResult Result, bool Abandoned);
    }
}
