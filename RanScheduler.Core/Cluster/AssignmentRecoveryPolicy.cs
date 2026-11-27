using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;

namespace RanScheduler.Core.Cluster;

/// <summary>
/// Leader 对一条台账行的处理动作。
/// </summary>
public enum AssignmentRecoveryAction
{
    /// <summary>无需处理。</summary>
    None = 0,

    /// <summary>接管旧任期的未开始分配：换任期但保留 (JobId, FiringTime)，不消耗重试预算。</summary>
    AdoptEpoch = 1,

    /// <summary>重新投递：换节点、状态回到 Assigned，消耗一次重试预算。</summary>
    Redispatch = 2,

    /// <summary>重试预算用尽：置为终态 Failed。</summary>
    GiveUp = 3
}

/// <summary>
/// 一次处理判定的结果，Reason 用于日志与 <c>assignment_error</c>。
/// </summary>
public readonly record struct AssignmentRecoveryDecision(AssignmentRecoveryAction Action, string Reason);

/// <summary>
/// 台账行的回收判定：把"是否需要重投 / 是否应放弃"从数据库访问中剥离成纯函数，
/// 便于在无 MySQL 的环境下覆盖租约、离线、失败重试与任期变更四类分支。
/// </summary>
public static class AssignmentRecoveryPolicy
{
    /// <summary>
    /// 判定一条台账行当前应如何处理。
    /// </summary>
    /// <param name="row">台账行（读取时的快照）</param>
    /// <param name="nowUtc">当前 UTC 时间</param>
    /// <param name="currentEpoch">当前有效 Leader 锁的任期</param>
    /// <param name="lease">分配租约时长</param>
    /// <param name="maxRetries">最大重试次数（首次投递之外）</param>
    /// <param name="nodeUnavailable">行所属节点是否失联（离线或心跳超时）</param>
    public static AssignmentRecoveryDecision Decide(
        JobAssignmentEntity row,
        DateTime nowUtc,
        long currentEpoch,
        TimeSpan lease,
        int maxRetries,
        bool nodeUnavailable)
    {
        // 终态：Completed 不再回收
        if (row.Status == (int)AssignmentStatus.Completed)
        {
            return new AssignmentRecoveryDecision(AssignmentRecoveryAction.None, "已完成");
        }

        // 任期变更：还没人开始执行的分配直接接管，避免旧任期行卡到租约过期
        if (row.Epoch != currentEpoch && row.Status == (int)AssignmentStatus.Assigned)
        {
            return new AssignmentRecoveryDecision(
                AssignmentRecoveryAction.AdoptEpoch,
                $"任期变更（行 epoch={row.Epoch}，当前 epoch={currentEpoch}），接管未开始的分配");
        }

        var needsRecovery = row.Status == (int)AssignmentStatus.Failed
            || nodeUnavailable
            || IsLeaseExpired(row, nowUtc, lease);

        if (!needsRecovery)
        {
            return new AssignmentRecoveryDecision(AssignmentRecoveryAction.None, "执行中且租约有效");
        }

        if (row.RetryCount >= maxRetries)
        {
            // 已经是 Failed 终态的行重复进入判定时不再重复判失败，也不重复告警
            return row.Status == (int)AssignmentStatus.Failed
                ? new AssignmentRecoveryDecision(
                    AssignmentRecoveryAction.None,
                    $"重试预算已用尽（{row.RetryCount}/{maxRetries}），保持失败终态")
                : new AssignmentRecoveryDecision(
                    AssignmentRecoveryAction.GiveUp,
                    $"重试预算已用尽（{row.RetryCount}/{maxRetries}）");
        }

        if (row.Status == (int)AssignmentStatus.Failed)
        {
            return new AssignmentRecoveryDecision(
                AssignmentRecoveryAction.Redispatch,
                $"执行失败，重试第 {row.RetryCount + 1}/{maxRetries} 次：{row.AssignmentError}");
        }

        if (nodeUnavailable)
        {
            return new AssignmentRecoveryDecision(
                AssignmentRecoveryAction.Redispatch,
                $"节点 {row.NodeId} 失联，重试第 {row.RetryCount + 1}/{maxRetries} 次");
        }

        return new AssignmentRecoveryDecision(
            AssignmentRecoveryAction.Redispatch,
            $"租约到期（>{lease.TotalSeconds}s），重试第 {row.RetryCount + 1}/{maxRetries} 次");
    }

    /// <summary>
    /// 判断一条非终态行是否已经超出执行租约：Executing 以认领时间为准，其余以分配时间为准。
    /// </summary>
    public static bool IsLeaseExpired(JobAssignmentEntity row, DateTime nowUtc, TimeSpan lease)
    {
        var baseline = row.Status == (int)AssignmentStatus.Executing
            ? row.ClaimedAt ?? row.AssignedAt
            : row.AssignedAt;

        return nowUtc - baseline > lease;
    }
}
