using SqlSugar;

namespace RanScheduler.Core.Db.Tables;

[SugarTable("cluster_nodes")]
public class ClusterNodeEntity
{
    [SugarColumn(IsPrimaryKey = true, ColumnName = "node_id")]
    public string NodeId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "node_address")]
    public string NodeAddress { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "node_role")]
    public int NodeRole { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; }

    [SugarColumn(ColumnName = "last_heartbeat")]
    public DateTime LastHeartbeat { get; set; }

    [SugarColumn(ColumnName = "task_count")]
    public int TaskCount { get; set; }

    [SugarColumn(ColumnName = "metrics", IsNullable = true)]
    public string? Metrics { get; set; }

    [SugarColumn(ColumnName = "created_at")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "updated_at")]
    public DateTime UpdatedAt { get; set; }
}

[SugarTable("cluster_leader_lock")]
public class ClusterLeaderLockEntity
{
    [SugarColumn(IsPrimaryKey = true, ColumnName = "lock_id")]
    public int LockId { get; set; } = 1;

    [SugarColumn(ColumnName = "leader_node_id")]
    public string LeaderNodeId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "acquired_at")]
    public DateTime AcquiredAt { get; set; }

    [SugarColumn(ColumnName = "expires_at")]
    public DateTime ExpiresAt { get; set; }

    /// <summary>
    /// Leader 任期：每次成功当选递增。台账行、Worker 认领都以该值做栅栏，旧任期的 Leader 无法再写入有效分配。
    /// </summary>
    [SugarColumn(ColumnName = "epoch")]
    public long Epoch { get; set; }
}

[SugarTable("job_assignments")]
public class JobAssignmentEntity
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnName = "assignment_id")]
    public long AssignmentId { get; set; }

    [SugarColumn(ColumnName = "job_id")]
    public long JobId { get; set; }

    /// <summary>
    /// 本次触发实例的调度时刻（epoch 毫秒），与 JobId 组成唯一键：一行 = 一个 firing。
    /// 手工触发（Admin TriggerJob）没有调度时刻，由写入方填当前毫秒。
    /// </summary>
    [SugarColumn(ColumnName = "firing_time")]
    public long FiringTime { get; set; }

    [SugarColumn(ColumnName = "node_id")]
    public string NodeId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "assigned_at")]
    public DateTime AssignedAt { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; }

    [SugarColumn(ColumnName = "execution_result", IsNullable = true)]
    public string? ExecutionResult { get; set; }

    [SugarColumn(ColumnName = "retry_count")]
    public int RetryCount { get; set; }

    [SugarColumn(ColumnName = "assignment_error", IsNullable = true)]
    public string? AssignmentError { get; set; }

    /// <summary>
    /// 创建该行的 Leader 任期，用于栅栏：Worker 只认领 Epoch 等于当前锁任期的行。
    /// </summary>
    [SugarColumn(ColumnName = "epoch")]
    public long Epoch { get; set; }

    /// <summary>
    /// Worker 赢得认领的时间；租约按该时间计算，为空表示尚未有人开始执行。
    /// </summary>
    [SugarColumn(ColumnName = "claimed_at", IsNullable = true)]
    public DateTime? ClaimedAt { get; set; }

    /// <summary>
    /// 执行结束时间（成功或失败），未结束为 null。
    /// </summary>
    [SugarColumn(ColumnName = "completed_at", IsNullable = true)]
    public DateTime? CompletedAt { get; set; }
}
