using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;

namespace RanScheduler.Core.Cluster;

/// <summary>
/// 孤儿台账判定：任务从 <c>RanTimeJob</c> 删除后，它遗留的未完成分配行永远不会被执行。
/// </summary>
/// <remarks>
/// 这些行必须一次性终态化（Failed + 耗尽重试预算），否则健康检查会每 5 秒重新处理它们：
/// 由于恢复策略看到 "Failed 且还有重试预算" 会再次尝试重投，而任务已不存在只能再标 Failed，
/// 每次 <c>completed_at</c> 都变化 → 重复写库 + 每个 firing 一条警告。线上曾因此每轮刷出上万行日志。
/// </remarks>
public static class OrphanAssignmentPolicy
{
    /// <summary>
    /// 从（已排除 Completed 的）台账行里挑出所属 Job 已不存在的行。
    /// </summary>
    /// <param name="rows">待检查的台账行</param>
    /// <param name="knownJobIds">当前仍存在的 JobId 集合（来自 RanTimeJob）</param>
    public static List<JobAssignmentEntity> SelectOrphans(
        IEnumerable<JobAssignmentEntity> rows,
        IReadOnlySet<long> knownJobIds)
    {
        return rows
            .Where(row => row.Status != (int)AssignmentStatus.Completed && !knownJobIds.Contains(row.JobId))
            .ToList();
    }
}
