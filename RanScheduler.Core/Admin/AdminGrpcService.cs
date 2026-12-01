using Grpc.Core;
using RanScheduler.Core.Admin;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.Trigger;
using RanScheduler.Core.Util;
using RanScheduler.Job;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace RanScheduler.Core.Admin
{
    public class AdminGrpcService : AdminService.AdminServiceBase
    {
        private readonly AbstractEngine _engine;
        private readonly ISqlSugarClient? _db;
        private readonly string _nodeId;
        private readonly DateTime _startTime;
        private readonly string _version;

        public AdminGrpcService(AbstractEngine engine, ISqlSugarClient? db, string nodeId)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _db = db;
            _nodeId = nodeId ?? "unknown";
            _startTime = DateTime.UtcNow;
            _version = GetType().Assembly.GetName().Version?.ToString() ?? "1.0.0";
        }

        /// <summary>
        /// 节点状态。RunningJobs / TotalJobs 是**任务**数量，不是 TaskSupervisor 的系统循环数：
        /// 之前取的是 metrics.TotalTasks，监控上会显示 "2/2"，而 Jobs 页一条也没有。
        /// </summary>
        public override async Task<EngineStatus> GetStatus(Empty request, ServerCallContext context)
        {
            var role = "Single";
            if (_engine is ClusterEngine)
            {
                role = DistributedContext.IsLeader ? "Leader" : "Worker";
            }

            var activeJobIds = new HashSet<long>();

            if (_db != null)
            {
                try
                {
                    var ids = await _db.Queryable<TimeJob>()
                        .Where(x => x.JobStatus == 0)
                        .Select(x => x.JobId)
                        .ToListAsync();
                    foreach (var id in ids)
                    {
                        activeJobIds.Add(id);
                    }
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Warning, $"[Admin] Failed to count jobs: {ex.Message}");
                }
            }

            foreach (var job in EngineContext.JobData.Values)
            {
                if (job.JobStatus == 0)
                {
                    activeJobIds.Add(job.JobId);
                }
            }

            var status = new EngineStatus
            {
                NodeId = _nodeId,
                NodeRole = role,
                EngineState = "Running",
                UptimeSeconds = (long)(DateTime.UtcNow - _startTime).TotalSeconds,
                RunningJobs = JobExecutorDispatcher.RunningJobs,
                ExecutedJobs = JobExecutorDispatcher.ExecutedJobs,
                TotalExecutions = JobExecutorDispatcher.TotalExecutions,
                TotalJobs = activeJobIds.Count,
                Version = _version
            };

            foreach (var runtime in _engine.RuntimeCapabilities)
            {
                status.Runtimes.Add(new RuntimeCapability
                {
                    Name = runtime.Name,
                    Available = runtime.Available,
                    Version = runtime.Version,
                    Executable = runtime.Executable,
                    Error = runtime.Error
                });
            }

            return status;
        }

        public override Task<ActionResult> StopEngine(StopRequest request, ServerCallContext context)
        {
            // Stop the engine in the background so the RPC response can be sent before the server shuts down
            _ = Task.Run(async () =>
            {
                await Task.Delay(500);
                try
                {
                    await _engine.StopAsync();
                }
                finally
                {
                    // 停完引擎后通知宿主退出：只停循环不退进程的话，rs stop 只能靠超时杀进程，
                    // 前台模式下还会以退出码 1 结束
                    EngineShutdown.Request();
                }
            });

            return Task.FromResult(new ActionResult
            {
                Success = true,
                Message = "Engine shutdown initiated"
            });
        }

        public override async Task<NodeList> GetNodes(Empty request, ServerCallContext context)
        {
            var result = new NodeList();

            if (_db == null) return result;

            try
            {
                var nodes = await _db.Queryable<ClusterNodeEntity>()
                    .OrderByDescending(x => x.LastHeartbeat)
                    .ToListAsync();

                foreach (var node in nodes)
                {
                    result.Nodes.Add(new NodeInfo
                    {
                        NodeId = node.NodeId,
                        NodeAddress = node.NodeAddress,
                        Role = node.NodeRole == 1 ? "Leader" : "Worker",
                        Status = GetNodeStatusText(node.Status),
                        LastHeartbeat = ToUnixSecondsUtc(node.LastHeartbeat),
                        TaskCount = node.TaskCount
                    });
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[Admin] Failed to get nodes: {ex.Message}");
            }

            return result;
        }

        public override async Task<NodeDetails> GetNodeDetails(NodeIdRequest request, ServerCallContext context)
        {
            if (_db == null) return new NodeDetails();

            var node = await _db.Queryable<ClusterNodeEntity>()
                .FirstAsync(x => x.NodeId == request.NodeId);

            if (node == null) return new NodeDetails();

            int assignedJobs = 0;
            try
            {
                assignedJobs = await _db.Queryable<JobAssignmentEntity>()
                    .Where(x => x.NodeId == request.NodeId)
                    .CountAsync();
            }
            catch { /* ignore */ }

            var proc = Process.GetCurrentProcess();
            double cpuPercent = 0;
            try
            {
                var uptime = DateTime.Now - proc.StartTime;
                if (uptime.TotalSeconds > 0)
                {
                    cpuPercent = (proc.TotalProcessorTime.TotalSeconds / (Environment.ProcessorCount * uptime.TotalSeconds)) * 100;
                }
            }
            catch { /* ignore */ }

            return new NodeDetails
            {
                NodeId = node.NodeId,
                NodeAddress = node.NodeAddress,
                Role = node.NodeRole == 1 ? "Leader" : "Worker",
                Status = GetNodeStatusText(node.Status),
                LastHeartbeat = ToUnixSecondsUtc(node.LastHeartbeat),
                TaskCount = node.TaskCount,
                AssignedJobs = assignedJobs,
                CpuPercent = cpuPercent,
                MemoryMb = proc.WorkingSet64 / (1024.0 * 1024.0)
            };
        }

        public override async Task<JobList> GetJobs(Empty request, ServerCallContext context)
        {
            var result = new JobList();
            var seenIds = new HashSet<long>();

            // 1. Try DB jobs first
            if (_db != null)
            {
                try
                {
                    var jobs = await _db.Queryable<TimeJob>()
                        .ToListAsync();

                    foreach (var job in jobs)
                    {
                        seenIds.Add(job.JobId);
                        result.Jobs.Add(new JobInfo
                        {
                            JobId = job.JobId,
                            JobName = job.JobName,
                            JobType = job.JobSourceType?.ToString() ?? "Unknown",
                            Status = job.JobStatus == 0
                                ? "Active"
                                : job.JobStatus == 3 ? "Completed" : "Inactive",
                            NextTrigger = job.NextReadableTriggerTime ?? "Unknown",
                            RetryCount = job.JobRetry
                        });
                    }
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error, $"[Admin] Failed to get DB jobs: {ex.Message}");
                }
            }

            // 2. Add Memory jobs from EngineContext (always include, even in DB mode)
            try
            {
                foreach (var kvp in EngineContext.JobData)
                {
                    var job = kvp.Value;
                    if (job == null || seenIds.Contains(job.JobId)) continue;

                    result.Jobs.Add(new JobInfo
                    {
                        JobId = job.JobId,
                        JobName = job.JobName,
                        JobType = job.JobSourceType?.ToString() ?? "Memory",
                        Status = job.JobStatus == 0 ? "Active" : "Inactive",
                        NextTrigger = job.NextReadableTriggerTime ?? "Unknown",
                        RetryCount = job.JobRetry
                    });
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[Admin] Failed to get memory jobs: {ex.Message}");
            }

            return result;
        }

        public override async Task<JobHistory> GetJobHistory(JobIdRequest request, ServerCallContext context)
        {
            var result = new JobHistory { JobId = request.JobId };

            if (_db == null) return result;

            try
            {
                var job = await _db.Queryable<TimeJob>()
                    .FirstAsync(x => x.JobId == request.JobId);

                if (job != null)
                {
                    result.JobName = job.JobName;
                }

                var assignments = await _db.Queryable<JobAssignmentEntity>()
                    .Where(x => x.JobId == request.JobId)
                    .OrderByDescending(x => x.AssignedAt)
                    .Take(20)
                    .ToListAsync();

                foreach (var a in assignments)
                {
                    result.Executions.Add(new ExecutionRecord
                    {
                        Timestamp = ToUnixSecondsUtc(a.AssignedAt),
                        Status = GetAssignmentStatusText(a.Status),
                        NodeId = a.NodeId,
                        ExecutionTimeMs = 0,
                        Log = a.ExecutionResult ?? ""
                    });
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[Admin] Failed to get job history: {ex.Message}");
            }

            return result;
        }

        public override async Task StreamLogs(LogStreamRequest request, IServerStreamWriter<LogEntry> responseStream, ServerCallContext context)
        {
            LoggerManager.LogSystem(LogLevel.Information, $"[Admin] Log stream requested for node {request.NodeId}");

            try
            {
                var tailLines = request.TailLines > 0 ? request.TailLines : 50;
                var typeFilter = request.LogType?.Trim() ?? string.Empty;
                // 按序号推进：缓冲区满员后条目会从头部丢，用数量比较会在窗口滑动时漏掉中间的日志
                long lastSent = 0;

                while (!context.CancellationToken.IsCancellationRequested)
                {
                    foreach (var log in LoggerManager.GetRecentLogs(tailLines).ToList())
                    {
                        if (log.Sequence <= lastSent)
                        {
                            continue;
                        }

                        if (!MatchesLogType(typeFilter, log.LogType))
                        {
                            continue;
                        }

                        if (request.JobId != 0 && log.JobId != request.JobId)
                        {
                            continue;
                        }

                        await responseStream.WriteAsync(new LogEntry
                        {
                            Timestamp = new DateTimeOffset(log.Timestamp).ToUnixTimeSeconds(),
                            Level = log.Level.ToString(),
                            Message = log.Message,
                            NodeId = log.NodeId,
                            JobId = log.JobId,
                            Sequence = log.Sequence,
                            LogType = log.LogType,
                            TimestampMs = new DateTimeOffset(log.Timestamp).ToUnixTimeMilliseconds()
                        });
                        lastSent = log.Sequence;
                    }

                    await Task.Delay(1000, context.CancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected, normal exit
            }
        }

        public override Task<SystemMetrics> GetSystemMetrics(Empty request, ServerCallContext context)
        {
            var proc = Process.GetCurrentProcess();
            double cpuPercent = 0;
            try
            {
                var uptime = DateTime.Now - proc.StartTime;
                if (uptime.TotalSeconds > 0)
                {
                    cpuPercent = (proc.TotalProcessorTime.TotalSeconds / (Environment.ProcessorCount * uptime.TotalSeconds)) * 100;
                }
            }
            catch { /* ignore */ }

            var totalMemory = GC.GetTotalMemory(false);
            double memoryPercent = 0;
            try
            {
                // Use GC memory as approximation; total physical memory requires OS-specific APIs
                var procMemoryMB = proc.WorkingSet64 / (1024.0 * 1024.0);
                memoryPercent = procMemoryMB > 0 ? (totalMemory / (proc.WorkingSet64 * 1.0)) * 100 : 0;
                if (memoryPercent > 100) memoryPercent = 100;
            }
            catch { /* ignore */ }

            return Task.FromResult(new SystemMetrics
            {
                CpuPercent = cpuPercent,
                MemoryMb = proc.WorkingSet64 / (1024.0 * 1024.0),
                MemoryPercent = memoryPercent,
                ThreadCount = proc.Threads.Count,
                TotalExecutions = JobExecutorDispatcher.TotalExecutions
            });
        }

        public override Task<ActionResult> TriggerJob(JobIdRequest request, ServerCallContext context)
        {
            // 手工触发的第一个可疑点是"请求里的 id 到底是多少"：CLI 界面显示的是它以为发出去的值，
            // 引擎实际收到什么只有这里说得清
            LoggerManager.LogSystem(LogLevel.Information,
                $"[Admin] TriggerJob requested with job_id={request.JobId}");

            try
            {
                var supervisor = _engine.TaskSupervisor;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await InternalJobTrigger.Trigger(request.JobId, supervisor);
                    }
                    catch (Exception ex)
                    {
                        LoggerManager.LogSystem(LogLevel.Error, $"[Admin] Manual trigger failed for Job {request.JobId}: {ex.Message}");
                    }
                });

                return Task.FromResult(new ActionResult
                {
                    Success = true,
                    Message = $"Job {request.JobId} trigger initiated"
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new ActionResult
                {
                    Success = false,
                    Message = $"Failed to trigger job: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// 新增一个任务（CLI 的"添加任务"入口）。
        /// </summary>
        /// <param name="request">任务定义：类型决定哪些字段必填</param>
        /// <param name="context">gRPC 调用上下文</param>
        /// <returns>成功时带回新任务的 id</returns>
        /// <remarks>
        /// 三种类型：
        /// <list type="bullet">
        /// <item><c>Memory</c>：进程内任务，执行体只记一条日志。只有 Memory 模式或需要"立刻看到它跑一次"时才有意义，
        /// 重启即消失；</item>
        /// <item><c>Dll</c>：程序集入口，写进 <c>RanTimeJob</c> 由引擎的 Dll 分发路径执行（单机走
        /// <c>AssemblyJobExecutor</c> 的路径式加载，集群走 <c>DllFileManager</c>）；</item>
        /// <item><c>Http</c>：远程调用。除了主记录还要写 <c>http_job_configs</c>——执行器正是按 job_id 读那张表，
        /// 只写主记录会得到一个每次执行都说"config not found"的任务，所以这里一次写两行，配置写失败就把主记录删掉。</item>
        /// </list>
        /// cron 交给 <c>AbstractEngine.AddJob</c> 校验（它拒绝无法解析的表达式）；认证密钥同样在这里加密，
        /// 没配密钥就直接拒绝，不落明文。
        /// </remarks>
        public override async Task<AddJobResult> AddJob(AddJobRequest request, ServerCallContext context)
        {
            try
            {
                return await AddJobCoreAsync(request);
            }
            catch (Exception ex)
            {
                // gRPC 只会把它变成 "Exception was thrown by handler"，不写日志就没法定位
                LoggerManager.LogSystem(LogLevel.Error,
                    $"[Admin] AddJob failed for '{request?.Name}': type='{request?.JobType}' " +
                    $"cron='{request?.Cron}' (len={(request?.Cron?.Length ?? 0)}) " +
                    $"address='{request?.AssemblyName}{request?.HttpUrl}' handler='{request?.HandlerName}': {ex}",
                    ex);
                return AddJobFailed($"Failed to add job: {ex.Message}");
            }
        }

        /// <summary>
        /// <see cref="AddJob"/> 的实际实现：外层只负责把异常转成可读的失败结果。
        /// </summary>
        private async Task<AddJobResult> AddJobCoreAsync(AddJobRequest request)
        {
            var name = request.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                return AddJobFailed("Job name is required.");
            }

            var cron = request.Cron?.Trim() ?? string.Empty;
            if (cron.Length == 0)
            {
                return AddJobFailed("Cron expression is required (for example '0/10 * * * * ?').");
            }

            var jobType = TryParseJobType(request.JobType);
            if (jobType == null)
            {
                return AddJobFailed(
                    $"Unsupported job type '{request.JobType}'. Use Memory, Dll, Http, Python, Go or Java.");
            }

            var jobKind = jobType.Value;

            if (jobKind is JobType.PythonScript or JobType.Go or JobType.Java)
            {
                if (string.IsNullOrWhiteSpace(request.ArtifactPath))
                {
                    return AddJobFailed(
                        "Python/Go/Java jobs need artifact_path: --script <path> / --binary <path> / --jar <path>.");
                }

                var runtimeError = await ValidateExternalRuntimeAsync(jobKind, request.AllowedNodes);
                if (runtimeError != null)
                {
                    return AddJobFailed(runtimeError);
                }
            }

            if (jobKind == JobType.Dll)
            {
                if (string.IsNullOrWhiteSpace(request.AssemblyName) || string.IsNullOrWhiteSpace(request.HandlerName))
                {
                    return AddJobFailed("Dll jobs need assembly_name and handler_name (Namespace.Type::Method).");
                }

                // 存储里没有这个程序集的任务，第一次执行必然失败。分布式模式在创建时就自检一次；
                // 单机/内存模式没有 cluster.dll_storage（单机读本地 dll-store），这里只能跳过。
                var storageConfig = AbstractEngine.Config.Cluster?.DllStorage;
                if (storageConfig != null)
                {
                    try
                    {
                        var store = DllFileStoreFactory.Create(storageConfig);
                        var stored = await store.GetInfoAsync(request.AssemblyName.Trim());
                        if (stored == null)
                        {
                            return AddJobFailed(
                                $"Assembly '{request.AssemblyName.Trim()}' is not in the DLL store ({storageConfig.Type}). " +
                                "Upload it first, or check the assembly name.");
                        }
                    }
                    catch (Exception ex) when (ex is NotSupportedException || ex is ArgumentException || ex is IOException)
                    {
                        // 存储配置本身不合法时交给配置校验/启动阶段报，不把它伪装成"程序集不存在"
                        LoggerManager.LogSystem(LogLevel.Warning,
                            $"[Admin] AddJob could not verify the DLL store: {ex.Message}");
                    }
                }
            }

            if (jobKind == JobType.Http)
            {
                if (!Uri.TryCreate(request.HttpUrl?.Trim(), UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    return AddJobFailed("Http jobs need http_url with an absolute http(s) address.");
                }
            }

            HttpJobAuthEntity? auth = null;
            if (jobKind == JobType.Http && request.HttpAuthType > 0)
            {
                var (authEntity, authError) = BuildAuthEntity(request);
                if (authError != null)
                {
                    return AddJobFailed(authError);
                }

                auth = authEntity;
            }

            var jobId = NextJobId();
            var job = new TimeJob(jobId, name, cron, BuildJobFunc(jobKind, name), Math.Max(request.MaxRetry, 0))
            {
                JobSourceType = jobKind,
                JobStatus = request.IsActive ? 0 : 1,
                JobRunType = request.RunType == 0 ? RunType.Once : RunType.Cron,
                JobData = jobKind is JobType.PythonScript or JobType.Go or JobType.Java
                    ? (string.IsNullOrWhiteSpace(request.RuntimeArgs) ? request.Description ?? string.Empty : request.RuntimeArgs)
                    : request.Description ?? string.Empty,
                JobAddress = jobKind switch
                {
                    JobType.Dll => request.AssemblyName.Trim(),
                    JobType.Http => request.HttpUrl.Trim(),
                    JobType.PythonScript or JobType.Go or JobType.Java => request.ArtifactPath.Trim(),
                    _ => string.Empty
                },
                JobFuncName = jobKind switch
                {
                    JobType.Dll => request.HandlerName.Trim(),
                    JobType.PythonScript or JobType.Java => request.HandlerName?.Trim() ?? string.Empty,
                    _ => string.Empty
                },
                AllowedNodes = string.IsNullOrWhiteSpace(request.AllowedNodes) ? null : request.AllowedNodes.Trim(),
                JobTimeoutSeconds = Math.Max(0, request.TimeoutSeconds),
                JobConcurrencyPolicy = request.ConcurrencyPolicy,
                AddTime = DateTime.UtcNow,
                UpdateTime = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            try
            {
                await _engine.AddJob(job);
            }
            catch (ArgumentException ex)
            {
                // cron 无法解析：AddJob 在写库之前就拒绝
                return AddJobFailed(ex.Message);
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[Admin] AddJob {name} failed", ex);
                return AddJobFailed($"Failed to add job: {ex.Message}");
            }

            if (jobKind == JobType.Http)
            {
                var configError = await WriteHttpJobConfigAsync(job, request, auth);
                if (configError != null)
                {
                    // 主记录已入库：留着它只会得到一条每次执行都报 "config not found" 的任务
                    await RemoveJobRecordAsync(job);
                    return AddJobFailed(configError);
                }
            }

            LoggerManager.LogSystem(LogLevel.Information,
                $"[Admin] Job {jobId} ({name}, {jobType}, cron '{cron}') added via admin API");

            return new AddJobResult
            {
                Success = true,
                Message = $"Job {jobId} ({name}) added.",
                JobId = jobId
            };
        }

        /// <summary>
        /// 更新任务，只修改 patch_json 中出现的字段；保留 JobId 与执行历史。
        /// </summary>
        public override async Task<ActionResult> UpdateJob(UpdateJobRequest request, ServerCallContext context)
        {
            var hasCachedJob = EngineContext.JobData.ContainsKey(request.JobId.ToString());
            if (_db == null && !hasCachedJob)
            {
                return new ActionResult { Success = false, Message = "This node has no database, so jobs cannot be updated." };
            }

            if (request.JobId <= 0)
            {
                return new ActionResult { Success = false, Message = "job_id is required." };
            }

            if (string.IsNullOrWhiteSpace(request.PatchJson))
            {
                return new ActionResult { Success = false, Message = "patch_json is required." };
            }

            JsonDocument patch;
            try
            {
                patch = JsonDocument.Parse(request.PatchJson);
            }
            catch (Exception ex)
            {
                return new ActionResult { Success = false, Message = $"Invalid patch_json: {ex.Message}" };
            }

            using (patch)
            {
                try
                {
                    var job = _db == null
                        ? null
                        : await _db.Queryable<TimeJob>().FirstAsync(x => x.JobId == request.JobId);
                    if (job == null)
                    {
                        // 内存任务没有独立的数据库行，直接更新 EngineContext。
                        if (EngineContext.JobData.TryGetValue(request.JobId.ToString(), out var cachedJob)
                            && cachedJob is TimeJob memoryJob)
                        {
                            var memoryRoot = patch.RootElement;
                            if (TryGetString(memoryRoot, "name", out var memoryName) && !string.IsNullOrWhiteSpace(memoryName))
                            {
                                memoryJob.JobName = memoryName.Trim();
                            }
                            if (TryGetString(memoryRoot, "cron", out var memoryCron))
                            {
                                if (!RanScheduler.Core.Cron.CronExpression.IsValidExpression(memoryCron.Trim()))
                                {
                                    return new ActionResult { Success = false, Message = $"Invalid cron expression '{memoryCron}'." };
                                }
                                memoryJob.JobCron = memoryCron.Trim();
                                memoryJob.RefreshNext(DateTimeOffset.UtcNow);
                            }
                            if (TryGetInt(memoryRoot, "retry", out var memoryRetry) || TryGetInt(memoryRoot, "max_retry", out memoryRetry))
                            {
                                memoryJob.JobRetry = Math.Max(0, memoryRetry);
                            }
                            if (TryGetBool(memoryRoot, "active", out var memoryActive))
                            {
                                memoryJob.JobStatus = memoryActive ? 0 : 1;
                            }
                            if (TryGetInt(memoryRoot, "run_type", out var memoryRunType))
                            {
                                memoryJob.JobRunType = memoryRunType == 0 ? RunType.Once : RunType.Cron;
                            }
                            EngineContext.UpdateJob(memoryJob);
                            LoggerManager.LogSystem(LogLevel.Information, $"[Admin] Job {request.JobId} updated (memory).");
                            return new ActionResult { Success = true, Message = $"Job {request.JobId} updated." };
                        }

                        return new ActionResult { Success = false, Message = $"Job {request.JobId} not found." };
                    }

                    var root = patch.RootElement;
                    var cronChanged = false;
                    var becameActive = false;

                    if (TryGetString(root, "name", out var name))
                    {
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            return new ActionResult { Success = false, Message = "name cannot be empty." };
                        }
                        job.JobName = name.Trim();
                    }

                    if (TryGetString(root, "cron", out var cron))
                    {
                        if (string.IsNullOrWhiteSpace(cron) || !RanScheduler.Core.Cron.CronExpression.IsValidExpression(cron.Trim()))
                        {
                            return new ActionResult { Success = false, Message = $"Invalid cron expression '{cron}'." };
                        }
                        job.JobCron = cron.Trim();
                        cronChanged = true;
                    }

                    if (TryGetString(root, "description", out var description))
                    {
                        if (job.JobSourceType is not (JobType.PythonScript or JobType.Go or JobType.Java))
                        {
                            job.JobData = description;
                        }
                    }

                    if (TryGetInt(root, "retry", out var retry) || TryGetInt(root, "max_retry", out retry))
                    {
                        job.JobRetry = Math.Max(0, retry);
                    }

                    if (TryGetString(root, "nodes", out var nodes) || TryGetString(root, "allowed_nodes", out nodes))
                    {
                        job.AllowedNodes = string.IsNullOrWhiteSpace(nodes) ? null : nodes.Trim();
                    }

                    if (TryGetString(root, "artifact_path", out var artifactPath))
                    {
                        if (job.JobSourceType is JobType.PythonScript or JobType.Go or JobType.Java)
                        {
                            if (string.IsNullOrWhiteSpace(artifactPath))
                            {
                                return new ActionResult { Success = false, Message = "artifact_path cannot be empty." };
                            }
                            job.JobAddress = artifactPath.Trim();
                        }
                    }

                    if (TryGetString(root, "handler", out var handler))
                    {
                        job.JobFuncName = handler.Trim();
                    }

                    if (TryGetString(root, "args", out var args) || TryGetString(root, "runtime_args", out args))
                    {
                        job.JobData = args;
                    }

                    if (TryGetInt(root, "timeout", out var timeout) || TryGetInt(root, "timeout_seconds", out timeout))
                    {
                        job.JobTimeoutSeconds = Math.Max(0, timeout);
                    }

                    if (TryGetInt(root, "concurrency", out var concurrency) || TryGetInt(root, "concurrency_policy", out concurrency))
                    {
                        job.JobConcurrencyPolicy = concurrency == 1 ? 1 : 0;
                    }

                    if (TryGetInt(root, "run_type", out var runType))
                    {
                        job.JobRunType = runType == 0 ? RunType.Once : RunType.Cron;
                    }

                    if (TryGetBool(root, "active", out var active))
                    {
                        job.JobStatus = active ? 0 : 1;
                        becameActive = active;
                    }

                    if (cronChanged || becameActive)
                    {
                        job.RefreshNext(DateTimeOffset.UtcNow);
                    }

                    job.UpdateTime = DateTime.UtcNow.ToLocalTime();
                    job.UpdatedAt = DateTime.UtcNow;
                    job.JobVersion++;

                    if (_db != null)
                    {
                        await _db.Updateable(job).ExecuteCommandAsync();
                    }

                    // 内存来源的任务没有独立数据库行，同步更新进程内缓存，避免列表与调度不一致。
                    if (EngineContext.JobData.TryGetValue(request.JobId.ToString(), out var cached) && cached != null)
                    {
                        cached.JobName = job.JobName;
                        cached.JobCron = job.JobCron;
                        cached.JobStatus = job.JobStatus;
                        cached.JobRetry = job.JobRetry;
                        cached.NextTriggerTime = job.NextTriggerTime;
                        cached.NextReadableTriggerTime = job.NextReadableTriggerTime;
                    }

                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[Admin] Job {request.JobId} updated (status={job.JobStatus}, cron='{job.JobCron}').");

                    return new ActionResult { Success = true, Message = $"Job {request.JobId} updated." };
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Error, $"[Admin] UpdateJob {request.JobId} failed", ex);
                    return new ActionResult { Success = false, Message = $"Failed to update job: {ex.Message}" };
                }
            }
        }

        private static bool TryGetString(JsonElement root, string name, out string value)
        {
            value = string.Empty;
            if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            value = property.GetString() ?? string.Empty;
            return true;
        }

        private static bool TryGetInt(JsonElement root, string name, out int value)
        {
            value = 0;
            if (!root.TryGetProperty(name, out var property))
            {
                return false;
            }
            if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value))
            {
                return true;
            }
            return false;
        }

        private static bool TryGetBool(JsonElement root, string name, out bool value)
        {
            value = false;
            if (!root.TryGetProperty(name, out var property))
            {
                return false;
            }
            if (property.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = property.GetBoolean();
                return true;
            }
            return false;
        }

        /// <summary>
        /// 外部语言任务预检：至少有一个候选在线节点具备所需运行时；没有能力信息的旧节点按未知放行。
        /// </summary>
        private async Task<string?> ValidateExternalRuntimeAsync(JobType kind, string? allowedNodes)
        {
            var runtime = JobRuntimeEligibility.RequiredRuntime(kind);
            if (_db == null || runtime == null)
            {
                return null;
            }

            try
            {
                var offlineSeconds = AbstractEngine.Config.Cluster?.NodeOfflineSeconds ?? 30;
                var cutoff = DateTime.UtcNow.Subtract(TimeSpan.FromSeconds(Math.Max(1, offlineSeconds)));
                var nodes = await _db.Queryable<ClusterNodeEntity>()
                    .Where(x => x.Status != (int)NodeStatus.Offline && x.LastHeartbeat > cutoff)
                    .ToListAsync();

                if (nodes.Count == 0)
                {
                    return null;
                }

                var candidates = nodes
                    .Where(n => JobNodeEligibility.IsEligible(allowedNodes, n.NodeId))
                    .ToList();

                if (candidates.Count > 0 && candidates.Any(n => JobRuntimeEligibility.IsEligible(kind, n.Metrics)))
                {
                    return null;
                }

                return $"No online node has the {runtime} runtime for {kind}. " +
                       $"Allowed nodes: {(string.IsNullOrWhiteSpace(allowedNodes) ? "(all)" : allowedNodes)}. " +
                       "Install the runtime or restrict --nodes to a capable node.";
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[Admin] AddJob runtime preflight failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 删除一个任务（按 job id）。
        /// </summary>
        /// <param name="request">目标任务 id</param>
        /// <param name="context">gRPC 调用上下文</param>
        /// <returns>找不到该任务时 <c>success=false</c></returns>
        public override async Task<ActionResult> RemoveJob(JobIdRequest request, ServerCallContext context)
        {
            if (_db == null)
            {
                return new ActionResult { Success = false, Message = "This node has no database, so jobs cannot be removed." };
            }

            if (request.JobId <= 0)
            {
                return new ActionResult { Success = false, Message = "job_id is required." };
            }

            try
            {
                var job = await _db.Queryable<TimeJob>().FirstAsync(x => x.JobId == request.JobId);
                if (job == null)
                {
                    if (!EngineContext.JobData.TryGetValue(request.JobId.ToString(), out var memoryJob) || memoryJob == null)
                    {
                        return new ActionResult
                        {
                            Success = false,
                            Message = $"Job {request.JobId} was not found."
                        };
                    }

                    await _engine.RemoveJob(memoryJob);
                    return new ActionResult { Success = true, Message = $"Job {request.JobId} removed." };
                }

                await _engine.RemoveJob(job);

                // 配置行跟着走：留下的孤儿配置会在 id 被再次使用时被新任务读到
                await _db.Deleteable<HttpJobConfigEntity>().Where(x => x.JobId == request.JobId).ExecuteCommandAsync();
                await _db.Deleteable<HttpJobAuthEntity>().Where(x => x.JobId == request.JobId).ExecuteCommandAsync();

                // 未完成的台账行永远不会再执行。必须一并终态化并耗尽重试预算：
                // 只删任务不处理台账的话，健康检查会每 5 秒把这些行重新判一次 Failed，
                // 每次 completed_at 变化 → 重复写库 + 每个 firing 一条 "Job 已不存在" 警告。
                try
                {
                    var maxRetries = AbstractEngine.Config.Cluster?.MaxAssignmentRetries ?? 3;
                    var now = DateTime.UtcNow;
                    var affected = await _db.Updateable<JobAssignmentEntity>()
                        .SetColumns(x => new JobAssignmentEntity
                        {
                            Status = (int)AssignmentStatus.Failed,
                            RetryCount = maxRetries,
                            AssignmentError = "Job removed via admin API",
                            CompletedAt = now
                        })
                        .Where(x => x.JobId == request.JobId
                            && (x.Status == (int)AssignmentStatus.Assigned
                                || x.Status == (int)AssignmentStatus.Executing))
                        .ExecuteCommandAsync();

                    if (affected > 0)
                    {
                        LoggerManager.LogSystem(LogLevel.Information,
                            $"[Admin] Job {request.JobId} removed; {affected} pending assignment(s) marked Failed");
                    }
                }
                catch (Exception cleanupEx)
                {
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[Admin] Job {request.JobId} removed, but pending assignment cleanup failed: {cleanupEx.Message}");
                }

                LoggerManager.LogSystem(LogLevel.Information, $"[Admin] Job {request.JobId} removed via admin API");
                return new ActionResult { Success = true, Message = $"Job {request.JobId} removed." };
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[Admin] RemoveJob {request.JobId} failed", ex);
                return new ActionResult { Success = false, Message = $"Failed to remove job: {ex.Message}" };
            }
        }

        /// <summary>
        /// 回报引擎实际使用的 DLL 存储：类型、解析后的绝对路径、该路径此刻是否存在。
        /// </summary>
        /// <remarks>
        /// 只读，不改任何状态。内存/单机模式的 <c>cluster</c> 为空，返回 <c>configured = false</c>，
        /// 调用方（WebAPI）据此说明"无法比对"，而不是误报不一致。
        /// </remarks>
        public override Task<EngineStorageInfo> GetStorageInfo(StorageInfoRequest request, ServerCallContext context)
        {
            var info = new EngineStorageInfo
            {
                Mode = AbstractEngine.Config.Mode switch
                {
                    0 => "memory",
                    1 => "single",
                    2 => "distributed",
                    _ => $"unknown({AbstractEngine.Config.Mode})"
                }
            };

            var storage = AbstractEngine.Config.Cluster?.DllStorage;
            if (storage == null)
            {
                return Task.FromResult(info);
            }

            info.Configured = true;
            info.Type = storage.Type ?? string.Empty;

            if (storage.Config != null
                && storage.Config.TryGetValue("path", out var raw)
                && !string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    info.Path = Path.GetFullPath(raw);
                    info.Exists = Directory.Exists(info.Path);
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[Admin] GetStorageInfo could not resolve '{raw}': {ex.Message}");
                    info.Path = raw;
                }
            }

            return Task.FromResult(info);
        }

        /// <summary>
        /// 解析任务类型串；空串按 Memory 处理（CLI 的默认值），无法识别时返回 null。
        /// </summary>
        private static JobType? TryParseJobType(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return JobType.Memory;
            }

            return Enum.TryParse<JobType>(raw.Trim(), ignoreCase: true, out var parsed) ? parsed : null;
        }

        /// <summary>
        /// 内存任务在进程内的执行体：只记一条日志并报成功。
        /// </summary>
        private static Func<IJobExecuteContext, JobExecuteResult>? BuildJobFunc(JobType jobType, string name)
        {
            if (jobType != JobType.Memory)
            {
                return null;
            }

            return ctx =>
            {
                var message = $"[{name}] executed at {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} (job {ctx.JobId})";
                LoggerManager.LogJob(LogLevel.Information, message, ctx.JobId);
                return new JobExecuteResult { IsSuccess = true, ExecuteLog = message, ExecuteResult = message };
            };
        }

        /// <summary>
        /// 把数据库里的 UTC 时刻换成 Unix 秒。
        /// </summary>
        /// <remarks>
        /// <c>job_assignments</c>、<c>cluster_nodes</c> 里的时刻都是引擎用 <c>DateTime.UtcNow</c> 写的，
        /// 但 MySQL 的 DATETIME 不带时区，读出来 <see cref="DateTimeKind.Unspecified"/>。
        /// 这时 <c>new DateTimeOffset(value)</c> 会按**本地**时区解释它：本地是 +08 就整体多 8 小时，
        /// CLI 的心跳时间会跑到未来。先标明 Kind 再换算才不会偏。
        /// </remarks>
        private static long ToUnixSecondsUtc(DateTime value)
        {
            var utc = value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return new DateTimeOffset(utc).ToUnixTimeSeconds();
        }

        /// <summary>
        /// 生成新任务 id：毫秒时间戳 + 两位随机，撞号时由调用方重试。
        /// </summary>
        private static long NextJobId()
        {
            var baseId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return baseId * 100 + Random.Shared.Next(0, 100);
        }

        /// <summary>
        /// 把 HTTP 任务的请求配置与认证行写进库。
        /// </summary>
        /// <returns>失败原因；成功时为 null</returns>
        private async Task<string?> WriteHttpJobConfigAsync(TimeJob job, AddJobRequest request, HttpJobAuthEntity? auth)
        {
            if (_db == null)
            {
                return "This node has no database, so an Http job cannot be configured.";
            }

            var method = string.IsNullOrWhiteSpace(request.HttpMethod)
                ? "GET"
                : request.HttpMethod.Trim().ToUpperInvariant();

            try
            {
                await _db.Insertable(new HttpJobConfigEntity
                {
                    JobId = job.JobId,
                    Url = request.HttpUrl.Trim(),
                    Method = method,
                    Headers = string.IsNullOrWhiteSpace(request.HttpHeaders) ? null : request.HttpHeaders.Trim(),
                    BodyTemplate = string.IsNullOrWhiteSpace(request.HttpBody) ? null : request.HttpBody,
                    TimeoutSeconds = 30
                }).ExecuteCommandAsync();

                if (auth != null)
                {
                    auth.JobId = job.JobId;
                    await _db.Insertable(auth).ExecuteCommandAsync();
                }

                return null;
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error, $"[Admin] AddJob {job.JobId}: writing http config failed", ex);
                return $"Failed to write the Http job configuration: {ex.Message}";
            }
        }

        /// <summary>
        /// 按认证类型构造认证行，敏感字段在这里加密。
        /// </summary>
        /// <returns>认证行与失败原因（成功时原因部分是 null）</returns>
        /// <remarks>
        /// 执行器用 <see cref="RanScheduler.Core.Util.SimpleEncryptor"/> 解密，所以这里必须加密写入；
        /// 没配密钥时 <c>Encrypt</c> 会抛异常——那种情况下直接拒绝这次创建，比落一份读不出来的密文好。
        /// </remarks>
        private static (HttpJobAuthEntity? Entity, string? Error) BuildAuthEntity(AddJobRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.HttpAuthSecret))
            {
                return (null, "http_auth_secret is required when http_auth_type is set.");
            }

            string secret;
            try
            {
                secret = RanScheduler.Core.Util.SimpleEncryptor.Encrypt(request.HttpAuthSecret);
            }
            catch (Exception ex)
            {
                return (null,
                    "Http job credentials cannot be stored: set RANSCHEDULER_HTTP_AUTH_KEYS (or " +
                    $"RANSCHEDULER_HTTP_AUTH_KEY) on this node first. {ex.Message}");
            }

            var entity = new HttpJobAuthEntity { AuthType = request.HttpAuthType };
            switch (request.HttpAuthType)
            {
                case 1: // Basic
                    entity.BasicUsername = request.HttpAuthUsername ?? string.Empty;
                    entity.BasicPassword = secret;
                    break;
                case 2: // Bearer
                    entity.BearerToken = secret;
                    break;
                case 3: // ApiKey
                    entity.ApiKeyHeader = string.IsNullOrWhiteSpace(request.HttpAuthUsername)
                        ? "X-API-Key"
                        : request.HttpAuthUsername.Trim();
                    entity.ApiKeyValue = secret;
                    break;
                default:
                    return (null,
                        $"http_auth_type {request.HttpAuthType} is not supported by the admin API " +
                        "(use 1=Basic, 2=Bearer or 3=ApiKey).");
            }

            return (entity, null);
        }

        /// <summary>
        /// 回滚刚写入的任务主记录（HTTP 配置写失败时用）。
        /// </summary>
        private async Task RemoveJobRecordAsync(TimeJob job)
        {
            try
            {
                await _engine.RemoveJob(job);
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[Admin] AddJob {job.JobId}: rolling back the job record failed: {ex.Message}");
            }
        }

        private static AddJobResult AddJobFailed(string message) =>
            new() { Success = false, Message = message };

        /// <summary>
        /// 日志类型过滤：空 / All 表示不过滤；其余按 System、Job 精确匹配。
        /// </summary>
        private static bool MatchesLogType(string? filter, string? logType)
        {
            if (string.IsNullOrWhiteSpace(filter) ||
                string.Equals(filter, "All", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return string.Equals(filter, logType, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetNodeStatusText(int status)
        {
            return status switch
            {
                0 => "Online",
                1 => "Offline",
                2 => "Suspected",
                _ => "Unknown"
            };
        }

        private static string GetAssignmentStatusText(int status)
        {
            return status switch
            {
                0 => "Assigned",
                1 => "Executing",
                2 => "Completed",
                3 => "Failed",
                _ => "Unknown"
            };
        }
    }
}
