-- RanScheduler cluster mode migration
CREATE TABLE IF NOT EXISTS cluster_nodes (
    node_id VARCHAR(64) PRIMARY KEY COMMENT '节点唯一标识',
    node_address VARCHAR(255) NOT NULL COMMENT '节点gRPC地址',
    node_role TINYINT NOT NULL DEFAULT 0 COMMENT '0:Worker, 1:Leader',
    status TINYINT NOT NULL DEFAULT 0 COMMENT '0:Online, 1:Offline, 2:Suspected',
    last_heartbeat DATETIME NOT NULL COMMENT '最后心跳时间',
    task_count INT DEFAULT 0 COMMENT '当前任务数',
    metrics JSON DEFAULT NULL COMMENT '节点指标JSON',
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    INDEX idx_status_role (status, node_role),
    INDEX idx_heartbeat (last_heartbeat)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='集群节点表';

CREATE TABLE IF NOT EXISTS cluster_leader_lock (
    lock_id INT PRIMARY KEY DEFAULT 1 COMMENT '锁ID，固定为1',
    leader_node_id VARCHAR(64) NOT NULL COMMENT '当前Leader节点ID',
    acquired_at DATETIME NOT NULL COMMENT '获取锁时间',
    expires_at DATETIME NOT NULL COMMENT '锁过期时间',
    epoch BIGINT NOT NULL DEFAULT 0 COMMENT 'Leader 任期，每次当选递增，用于台账写入的栅栏',
    INDEX idx_expires (expires_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='Leader选举锁表';

CREATE TABLE IF NOT EXISTS job_assignments (
    assignment_id BIGINT AUTO_INCREMENT PRIMARY KEY COMMENT '分配记录ID',
    job_id BIGINT NOT NULL COMMENT '任务ID',
    firing_time BIGINT NOT NULL COMMENT '本次触发实例的调度时刻(epoch ms)，与 job_id 组成唯一键',
    node_id VARCHAR(64) NOT NULL COMMENT '分配到的节点ID',
    assigned_at DATETIME NOT NULL COMMENT '分配时间',
    status TINYINT NOT NULL DEFAULT 0 COMMENT '0:Assigned, 1:Executing, 2:Completed, 3:Failed',
    epoch BIGINT NOT NULL DEFAULT 0 COMMENT '创建该行的 Leader 任期，Worker 只认领等于当前任期的行',
    claimed_at DATETIME NULL COMMENT 'Worker 认领时间，执行租约的基准',
    completed_at DATETIME NULL COMMENT '执行结束时间（成功或失败）',
    execution_result TEXT COMMENT '执行结果',
    retry_count INT NOT NULL DEFAULT 0 COMMENT '已消耗的重试次数，回收重投时递增',
    assignment_error TEXT NULL COMMENT '最近一次失败/回收原因',
    UNIQUE KEY uk_job_firing (job_id, firing_time),
    INDEX idx_node_status (node_id, status),
    INDEX idx_job (job_id),
    INDEX idx_status_assigned (status, assigned_at),
    INDEX idx_status_claimed (status, claimed_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='任务分配台账：一行 = 一个触发实例';
