using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Job;
using SqlSugar;

namespace RanScheduler.Core.Cluster;

public interface IJobDistributor
{
    /// <summary>
    /// 为一个 firing 选执行节点。
    /// </summary>
    /// <param name="job">任务定义（哈希类策略需要 JobId）</param>
    /// <param name="allowedNodes">任务限定的节点，逗号分隔；未设置表示不限</param>
    /// <param name="availableWorkers">候选节点</param>
    /// <returns>选中的节点 ID；没有任何节点满足任务的节点限制时返回 null</returns>
    string? SelectWorkerForJob(IJob job, string? allowedNodes, List<ClusterNodeEntity> availableWorkers);

    /// <summary>
    /// 可派单节点：状态非 Offline 且心跳在 NodeOfflineSeconds 窗口内。
    /// </summary>
    Task<List<ClusterNodeEntity>> GetAvailableNodesAsync();

    /// <summary>
    /// 为一个 firing 插入台账行（一行 = 一个触发实例）。返回 false 表示该 (JobId, FiringTime) 已存在。
    /// </summary>
    Task<bool> RecordAssignmentAsync(JobAssignmentEntity assignment);

    /// <summary>
    /// 查询可认领的行：只返回本节点、状态为 Assigned 的行；Executing 行归认领者所有，不再重复投递。
    /// </summary>
    Task<List<JobAssignmentEntity>> GetPendingAssignmentsAsync(string nodeId);

    /// <summary>
    /// 把 firing 时刻早于 cutoff 的 Assigned 行直接终态化：状态 Failed、重试预算用尽，
    /// 让恢复策略不再重投这些错过窗口的触发。返回受影响行数。
    /// </summary>
    Task<int> ExpireStaleAssignmentsAsync(long cutoffFiringTimeMs, int maxRetries, DateTime nowUtc);

    /// <summary>
    /// 条件认领：只有 Assigned 且任期等于当前锁任期的行才能被本节点改为 Executing。
    /// 返回 false 表示竞争失败（行已被他人认领、已被回收或任期已过期），调用方必须跳过本次执行。
    /// </summary>
    Task<bool> TryClaimAssignmentAsync(long assignmentId, string nodeId, long currentEpoch, DateTime claimedAt);

    /// <summary>
    /// 定向写入执行结果：只允许认领者本人、且行仍处于 Executing 时落地，避免覆盖已被回收重投的行。
    /// </summary>
    Task<bool> CompleteAssignmentAsync(long assignmentId, string nodeId, AssignmentStatus status, string? result, DateTime completedAt);

    /// <summary>
    /// 条件重投：把行改回 Assigned 并换节点，可选消耗一次重试预算。
    /// 乐观并发条件为 (Epoch, Status, RetryCount) 三者都与读取时一致，多个 Leader 竞争时只有一个能改到行。
    /// </summary>
    Task<bool> TryRedispatchAsync(
        JobAssignmentEntity observed,
        string newNodeId,
        long newEpoch,
        bool consumeRetry,
        string? reason,
        DateTime assignedAt);

    /// <summary>
    /// 条件判失败：把行置为终态 Failed，条件与重投相同（乐观并发），避免覆盖已被推进的行。
    /// </summary>
    Task<bool> TryMarkFailedAsync(JobAssignmentEntity observed, string reason, DateTime completedAt);

    Task<List<JobAssignmentEntity>> GetAssignmentsForNodeAsync(string nodeId);
}

public class JobDistributor : IJobDistributor
{
    private readonly DistributionStrategy _strategy;
    private readonly int _offlineSeconds;

    // 进程级轮询计数：InternalJobTrigger 每次 firing 都会 new JobDistributor，
    // 实例字段会从 0 重置，导致 LeastTasks 的 tie-break 永远选同一个候选节点。
    private static int _roundRobinIndex = 0;

    public JobDistributor(ISqlSugarClient db, ClusterConfig config)
    {
        _strategy = Enum.Parse<DistributionStrategy>(config.DistributionStrategy, true);
        _offlineSeconds = config.NodeOfflineSeconds;
    }

    private SqlSugarClient GetDb()
    {
        return DbFactory.GetClient();
    }

    public async Task<List<ClusterNodeEntity>> GetAvailableNodesAsync()
    {
        var cutoff = DateTime.UtcNow.Subtract(TimeSpan.FromSeconds(_offlineSeconds));
        using var db = GetDb();
        return await db.Queryable<ClusterNodeEntity>()
            .Where(x => x.Status != (int)NodeStatus.Offline && x.LastHeartbeat > cutoff)
            .ToListAsync();
    }

    public string? SelectWorkerForJob(IJob job, string? allowedNodes, List<ClusterNodeEntity> availableWorkers)
    {
        // 节点限制必须在派单时执行：派给不允许的节点，Worker 会在执行前抛异常，
        // 该 firing 直接算失败并消耗重试预算
        var eligible = availableWorkers
            .Where(w => JobNodeEligibility.IsEligible(allowedNodes, w.NodeId))
            .Where(w => JobRuntimeEligibility.IsEligible(job, w))
            .ToList();

        if (eligible.Count == 0) return null;

        return _strategy switch
        {
            DistributionStrategy.RoundRobin => SelectByRoundRobin(eligible),
            DistributionStrategy.LeastTasks => SelectByLeastTasks(eligible),
            DistributionStrategy.ConsistentHash => SelectByConsistentHash(job, eligible),
            DistributionStrategy.Random => SelectByRandom(eligible),
            _ => SelectByLeastTasks(eligible)
        };
    }

    private string SelectByRoundRobin(List<ClusterNodeEntity> workers)
    {
        var index = Interlocked.Increment(ref _roundRobinIndex) % workers.Count;
        return workers[index].NodeId;
    }

    private string SelectByLeastTasks(List<ClusterNodeEntity> workers)
    {
        // TaskCount 只代表“当前正在执行”，快速任务在两次心跳之间通常都是 0。
        // 只按 TaskCount 排序会让 OrderBy 的稳定排序永远选中同一个节点（通常是列表第一个），
        // 结果是所有任务都压在 node-01 上。负载相同时用轮询 tie-break，保证多 Worker 真正参与。
        var minTasks = workers.Min(w => w.TaskCount);
        var candidates = workers
            .Where(w => w.TaskCount == minTasks)
            .OrderBy(w => w.NodeId, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 1)
        {
            return candidates[0].NodeId;
        }

        var index = (int)((uint)Interlocked.Increment(ref _roundRobinIndex) % (uint)candidates.Count);
        return candidates[index].NodeId;
    }

    /// <summary>
    /// 最高随机权重（rendezvous）哈希：对每个 (JobId, NodeId) 求稳定权重，取最大者。
    /// </summary>
    /// <remarks>
    /// 不再用 <c>JobId.GetHashCode() % workers.Count</c>：那是取模分片，节点增减时几乎全部任务都会
    /// 重新映射，而且结果依赖 <c>GetAvailableNodesAsync</c> 的返回顺序（该查询没有 ORDER BY）。
    /// 取模还有一个边界：<c>Math.Abs(int.MinValue)</c> 会抛 <see cref="OverflowException"/>，
    /// JobId 的哈希恰好是 int.MinValue 时派单直接失败。
    /// rendezvous 对节点列表顺序不敏感，节点增减只影响原本落在该节点上的任务，也没有取模边界。
    /// 权重用 FNV-1a 而不是 <c>string.GetHashCode()</c>：后者每个进程不同，同一任务重启后会换节点。
    /// </remarks>
    private static string SelectByConsistentHash(IJob job, List<ClusterNodeEntity> workers)
    {
        ClusterNodeEntity? best = null;
        var bestWeight = 0UL;

        foreach (var worker in workers)
        {
            var weight = Weight(job.JobId, worker.NodeId);
            if (best is null
                || weight > bestWeight
                || (weight == bestWeight && string.CompareOrdinal(worker.NodeId, best.NodeId) > 0))
            {
                best = worker;
                bestWeight = weight;
            }
        }

        return best!.NodeId;
    }

    /// <summary>FNV-1a 64 位：跨进程稳定的哈希，不受节点列表顺序影响。</summary>
    private static ulong Weight(long jobId, string nodeId)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offsetBasis;
        foreach (var ch in $"{jobId}|{nodeId}")
        {
            hash ^= ch;
            hash *= prime;
        }

        return hash;
    }

    private static string SelectByRandom(List<ClusterNodeEntity> workers)
    {
        var random = new Random();
        return workers[random.Next(workers.Count)].NodeId;
    }

    public async Task<bool> RecordAssignmentAsync(JobAssignmentEntity assignment)
    {
        using var db = GetDb();
        try
        {
            return await db.Insertable(assignment).ExecuteCommandAsync() > 0;
        }
        catch (Exception)
        {
            // 唯一键 (job_id, firing_time) 撞键 = 该 occurrence 已经入账；先确认行确实存在，再吞掉异常
            var exists = await db.Queryable<JobAssignmentEntity>()
                .AnyAsync(x => x.JobId == assignment.JobId && x.FiringTime == assignment.FiringTime);
            if (exists)
            {
                return false;
            }

            throw;
        }
    }

    public async Task<List<JobAssignmentEntity>> GetPendingAssignmentsAsync(string nodeId)
    {
        using var db = GetDb();
        return await db.Queryable<JobAssignmentEntity>()
            .Where(x => x.NodeId == nodeId && x.Status == (int)AssignmentStatus.Assigned)
            .OrderBy(x => x.FiringTime)
            .ToListAsync();
    }

    public async Task<int> ExpireStaleAssignmentsAsync(long cutoffFiringTimeMs, int maxRetries, DateTime nowUtc)
    {
        using var db = GetDb();
        return await db.Updateable<JobAssignmentEntity>()
            .SetColumns(x => new JobAssignmentEntity
            {
                Status = (int)AssignmentStatus.Failed,
                RetryCount = maxRetries,
                AssignmentError = "Firing expired before execution (misfire grace exceeded).",
                CompletedAt = nowUtc
            })
            .Where(x => x.Status == (int)AssignmentStatus.Assigned
                && x.FiringTime > 0
                && x.FiringTime < cutoffFiringTimeMs)
            .ExecuteCommandAsync();
    }

    public async Task<bool> TryClaimAssignmentAsync(long assignmentId, string nodeId, long currentEpoch, DateTime claimedAt)
    {
        using var db = GetDb();
        // 单条条件更新即认领：状态与任期同时匹配才算赢，否则本次不执行
        var affected = await db.Updateable<JobAssignmentEntity>()
            .SetColumns(x => new JobAssignmentEntity
            {
                Status = (int)AssignmentStatus.Executing,
                NodeId = nodeId,
                ClaimedAt = claimedAt
            })
            .Where(x => x.AssignmentId == assignmentId
                && x.Status == (int)AssignmentStatus.Assigned
                && x.Epoch == currentEpoch)
            .ExecuteCommandAsync();

        return affected == 1;
    }

    public async Task<bool> CompleteAssignmentAsync(long assignmentId, string nodeId, AssignmentStatus status, string? result, DateTime completedAt)
    {
        using var db = GetDb();
        // 只允许认领者本人、且行仍是 Executing 时写结果；行被回收重投后这里会命中 0 行
        var affected = await db.Updateable<JobAssignmentEntity>()
            .SetColumns(x => new JobAssignmentEntity
            {
                Status = (int)status,
                ExecutionResult = result,
                CompletedAt = completedAt
            })
            .Where(x => x.AssignmentId == assignmentId
                && x.NodeId == nodeId
                && x.Status == (int)AssignmentStatus.Executing)
            .ExecuteCommandAsync();

        return affected == 1;
    }

    public async Task<bool> TryRedispatchAsync(
        JobAssignmentEntity observed,
        string newNodeId,
        long newEpoch,
        bool consumeRetry,
        string? reason,
        DateTime assignedAt)
    {
        using var db = GetDb();
        var nextRetryCount = consumeRetry ? observed.RetryCount + 1 : observed.RetryCount;

        var affected = await db.Updateable<JobAssignmentEntity>()
            .SetColumns(x => new JobAssignmentEntity
            {
                NodeId = newNodeId,
                Status = (int)AssignmentStatus.Assigned,
                AssignedAt = assignedAt,
                ClaimedAt = null,
                CompletedAt = null,
                ExecutionResult = null,
                RetryCount = nextRetryCount,
                AssignmentError = reason,
                Epoch = newEpoch
            })
            .Where(x => x.AssignmentId == observed.AssignmentId
                && x.Epoch == observed.Epoch
                && x.Status == observed.Status
                && x.RetryCount == observed.RetryCount)
            .ExecuteCommandAsync();

        return affected == 1;
    }

    public async Task<bool> TryMarkFailedAsync(JobAssignmentEntity observed, string reason, DateTime completedAt)
    {
        using var db = GetDb();
        var affected = await db.Updateable<JobAssignmentEntity>()
            .SetColumns(x => new JobAssignmentEntity
            {
                Status = (int)AssignmentStatus.Failed,
                AssignmentError = reason,
                CompletedAt = completedAt
            })
            .Where(x => x.AssignmentId == observed.AssignmentId
                && x.Epoch == observed.Epoch
                && x.Status == observed.Status
                && x.RetryCount == observed.RetryCount)
            .ExecuteCommandAsync();

        return affected == 1;
    }

    public async Task<List<JobAssignmentEntity>> GetAssignmentsForNodeAsync(string nodeId)
    {
        using var db = GetDb();
        return await db.Queryable<JobAssignmentEntity>()
            .Where(x => x.NodeId == nodeId)
            .ToListAsync();
    }
}
