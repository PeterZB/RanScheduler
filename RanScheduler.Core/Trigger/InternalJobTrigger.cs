using RanScheduler.Core.Db;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.RanTask;
using RanScheduler.Core.Util;
using RanScheduler.Job;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;
using SqlSugar;
using System.Threading;

namespace RanScheduler.Core.Trigger
{
    public class InternalJobTrigger
    {
        private static readonly ConcurrentDictionary<long, byte> SingleRunning = new();
        /// <summary>
        /// 触发一个调度 occurrence。
        /// </summary>
        /// <param name="jobId">Job ID</param>
        /// <param name="firingTime">本次触发实例的调度时刻（epoch 毫秒），与 JobId 一起构成台账唯一键</param>
        /// <param name="supervisor">TaskSupervisor</param>
        public static async Task Trigger(long jobId, long firingTime, TaskSupervisor supervisor)
        {
            // Memory Job 优先：无论分布式还是 Single 模式，本地直接执行
            if (EngineContext.JobData.TryGetValue(jobId.ToString(), out var memJob) && memJob != null)
            {
                var executor = new JobExecutorDispatcher();
                var nodeId = string.IsNullOrEmpty(DistributedContext.NodeId) ? "single-node" : DistributedContext.NodeId;
                await executor.ExecuteAsync(jobId, supervisor, null, null, nodeId);
                return;
            }

            // 非 Memory Job：分布式模式下 Leader 分配，Worker 由 WorkerExecutor 执行
            if (SchedulerEngine.Config.Mode == (int)EngineRunMode.Distributed)
            {
                if (DistributedContext.IsLeader)
                {
                    await CreateJobAssignmentAsync(jobId, firingTime);
                }
                return;
            }
            
            // Single 模式：本地直接执行，并把本次 firing 写进 job_assignments 供历史查询
            var singleExecutor = new JobExecutorDispatcher();
            var singleNodeId = string.IsNullOrEmpty(DistributedContext.NodeId) ? "single-node" : DistributedContext.NodeId;
            var occurrence = firingTime > 0 ? firingTime : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var concurrencyPolicy = await GetConcurrencyPolicyAsync(jobId);
            if (concurrencyPolicy == 1 && !SingleRunning.TryAdd(jobId, 0))
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Job {jobId} skipped: previous firing still running (concurrency=forbid)");
                return;
            }

            try
            {
                var (shouldExecute, assignmentId) = await TryCreateSingleAssignmentAsync(jobId, occurrence, singleNodeId);
                if (!shouldExecute)
                {
                    return;
                }

                try
                {
                    var result = await singleExecutor.ExecuteAsync(jobId, supervisor, null, null, singleNodeId);
                    if (assignmentId.HasValue)
                    {
                        await CompleteSingleAssignmentAsync(
                            assignmentId.Value,
                            result?.IsSuccess == true ? AssignmentStatus.Completed : AssignmentStatus.Failed,
                            result?.ExecuteLog,
                            result?.IsSuccess == true ? null : result?.ExecuteLog);
                    }
                }
                catch (Exception ex)
                {
                    if (assignmentId.HasValue)
                    {
                        await CompleteSingleAssignmentAsync(assignmentId.Value, AssignmentStatus.Failed, null, ex.Message);
                    }
                    throw;
                }
            }
            finally
            {
                if (concurrencyPolicy == 1)
                {
                    SingleRunning.TryRemove(jobId, out _);
                }
            }
        }

        /// <summary>读取任务的并发策略；查询失败按允许重叠处理，不阻断执行。</summary>
        private static async Task<int> GetConcurrencyPolicyAsync(long jobId)
        {
            try
            {
                using var db = DbFactory.GetClient();
                if (db == null) return 0;
                var job = await db.Queryable<TimeJob>().FirstAsync(x => x.JobId == jobId);
                return job?.JobConcurrencyPolicy ?? 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Single 模式下为一次 firing 写台账：已存在同一 occurrence 时返回 false，避免重复执行。
        /// 写台账失败不阻断执行，只是这次没有历史记录。
        /// </summary>
        private static async Task<(bool Execute, long? AssignmentId)> TryCreateSingleAssignmentAsync(
            long jobId, long occurrence, string nodeId)
        {
            try
            {
                using var db = DbFactory.GetClient();
                if (db == null)
                {
                    return (true, null);
                }

                var existing = await db.Queryable<JobAssignmentEntity>()
                    .FirstAsync(x => x.JobId == jobId && x.FiringTime == occurrence);
                if (existing != null)
                {
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[System] Job {jobId} firing {occurrence} already recorded; skip duplicate execution");
                    return (false, null);
                }

                var now = DateTime.UtcNow;
                var assignment = new JobAssignmentEntity
                {
                    JobId = jobId,
                    FiringTime = occurrence,
                    NodeId = nodeId,
                    AssignedAt = now,
                    ClaimedAt = now,
                    Status = (int)AssignmentStatus.Executing,
                    RetryCount = 0,
                    Epoch = 0
                };
                var assignmentId = await db.Insertable(assignment).ExecuteReturnBigIdentityAsync();
                return (true, assignmentId);
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Could not record single-mode assignment for Job {jobId} firing {occurrence}; execution continues without history",
                    ex);
                return (true, null);
            }
        }

        /// <summary>
        /// 写回 Single 模式下的执行结果；失败只记日志，不影响调度主流程。
        /// </summary>
        private static async Task CompleteSingleAssignmentAsync(
            long assignmentId, AssignmentStatus status, string? result, string? error)
        {
            try
            {
                using var db = DbFactory.GetClient();
                if (db == null)
                {
                    return;
                }

                var now = DateTime.UtcNow;
                await db.Updateable<JobAssignmentEntity>()
                    .SetColumns(x => new JobAssignmentEntity
                    {
                        Status = (int)status,
                        ExecutionResult = result,
                        CompletedAt = now,
                        AssignmentError = error
                    })
                    .Where(x => x.AssignmentId == assignmentId)
                    .ExecuteCommandAsync();
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Could not complete single-mode assignment {assignmentId}", ex);
            }
        }

        /// <summary>
        /// 无调度时刻的触发入口（手工触发等）：按 FiringTime = 0 委托给带触发时刻的重载。
        /// </summary>
        public static Task Trigger(long jobId, TaskSupervisor supervisor)
        {
            return Trigger(jobId, 0, supervisor);
        }

        /// <summary>
        /// Leader 侧写入一个 firing 的台账行：一行 = 一个触发实例，(JobId, FiringTime) 唯一。
        /// 写入前确认本节点仍持有 DistributedContext.LeaderEpoch 对应的锁，旧 Leader 不再产生新分配。
        /// </summary>
        private static async Task CreateJobAssignmentAsync(long jobId, long firingTime)
        {
            try
            {
                using var db = DbFactory.GetClient();
                if (db == null) return;

                var config = SchedulerEngine.Config.Cluster;
                if (config == null) return;

                // 手工触发没有调度时刻，用当前时刻作为 firing，保证每次手工触发都是独立实例
                var occurrence = firingTime > 0 ? firingTime : DateTimeOffset.UtcNow.GetMiliSeconds();

                // 获取 Job 详情
                var job = await db.Queryable<TimeJob>().FirstAsync(x => x.JobId == jobId);
                if (job == null) return;
                // 去除不可运行的job
                if (job.JobStatus != 0) return;

                if (job.JobConcurrencyPolicy == 1)
                {
                    var active = await db.Queryable<JobAssignmentEntity>().AnyAsync(x =>
                        x.JobId == jobId &&
                        (x.Status == (int)AssignmentStatus.Assigned || x.Status == (int)AssignmentStatus.Executing));
                    if (active)
                    {
                        LoggerManager.LogSystem(LogLevel.Warning,
                            $"[System] [Leader] Job {jobId} firing {firingTime} skipped: previous firing still active (concurrency=forbid)");
                        return;
                    }
                }

                var distributor = new JobDistributor(db, config);
                var election = new LeaderElection(db, config);

                // 栅栏：台账行必须由仍持有当前任期的 Leader 写入
                var heldEpoch = await election.GetCurrentEpochAsync(DistributedContext.NodeId);
                if (heldEpoch <= 0 || heldEpoch != DistributedContext.LeaderEpoch)
                {
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[System] [Leader] 任期已失效（本地 epoch={DistributedContext.LeaderEpoch}，锁 epoch={heldEpoch}），跳过 Job {jobId} firing {occurrence} 的分配");
                    return;
                }

                // 获取可用节点（包括 Leader）
                var nodes = await distributor.GetAvailableNodesAsync();
                if (nodes.Count == 0)
                {
                    LoggerManager.LogSystem(LogLevel.Error, $"[System] [Leader] No nodes available for Job {jobId}");
                    return;
                }

                var selectedNodeId = distributor.SelectWorkerForJob(job, job.AllowedNodes, nodes);
                if (string.IsNullOrEmpty(selectedNodeId))
                {
                    // 任务限定的节点都不在线：留痕，否则该 firing 会无痕消失
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[System] [Leader] Job {jobId} 限定的节点（AllowedNodes={job.AllowedNodes}）当前没有可用的，firing {occurrence} 跳过");
                    return;
                }

                var assignment = new JobAssignmentEntity
                {
                    JobId = jobId,
                    FiringTime = occurrence,
                    NodeId = selectedNodeId,
                    AssignedAt = DateTime.UtcNow,
                    Status = (int)RanScheduler.Core.Config.AssignmentStatus.Assigned,
                    RetryCount = 0,
                    Epoch = heldEpoch
                };

                if (await distributor.RecordAssignmentAsync(assignment))
                {
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[System] [Leader] Assigned Job {jobId} ({job.JobName}) firing {occurrence} to {selectedNodeId} (epoch={heldEpoch})");
                }
                else
                {
                    // 唯一键已存在：同一 occurrence 重复触发，不产生第二行
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[System] [Leader] Job {jobId} firing {occurrence} 已入账，忽略重复触发");
                }
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"[System] [Leader] Failed to create assignment for Job {jobId}", ex);
            }
        }
    }
}
