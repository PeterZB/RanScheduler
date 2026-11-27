-- RanScheduler 集群台账改为"一个 firing 一行"的升级脚本（2026-09-10）
-- 适用：已经用 scripts/db-migration-cluster.sql 建过表、且表结构为旧版（job_assignments 带 uk_job_node 唯一键）的库。
-- 全新安装请直接用更新后的 scripts/db-migration-cluster.sql，不需要执行本脚本。
--
-- 变更要点：
--   1. job_assignments 以 (job_id, firing_time) 作为唯一键，一行代表一次触发实例；
--      旧的 uk_job_node(job_id, node_id) 必须删除，否则同一 Job 派给同一节点的第二次触发会插入失败。
--   2. 新增 epoch（Leader 任期栅栏）、claimed_at/completed_at（租约与终态时间）、
--      retry_count/assignment_error（重试预算与失败原因）。
--   3. cluster_leader_lock 新增 epoch：每次当选递增，旧 Leader 的台账行写入会被栅栏拒绝。

USE ran;

-- 1. Leader 锁表增加任期号
ALTER TABLE cluster_leader_lock
    ADD COLUMN epoch BIGINT NOT NULL DEFAULT 0 COMMENT 'Leader 任期，每次当选递增' AFTER expires_at;

-- 2. 台账表结构升级
ALTER TABLE job_assignments
    ADD COLUMN firing_time BIGINT NOT NULL DEFAULT 0 COMMENT '本次触发实例的调度时刻(epoch ms)' AFTER job_id,
    ADD COLUMN epoch BIGINT NOT NULL DEFAULT 0 COMMENT '创建该行的 Leader 任期' AFTER status,
    ADD COLUMN claimed_at DATETIME NULL COMMENT 'Worker 认领时间，租约基准' AFTER epoch,
    ADD COLUMN completed_at DATETIME NULL COMMENT '执行结束时间' AFTER claimed_at,
    ADD COLUMN retry_count INT NOT NULL DEFAULT 0 COMMENT '已消耗的重试次数' AFTER execution_result,
    ADD COLUMN assignment_error TEXT NULL COMMENT '最近一次失败/回收原因' AFTER retry_count;

-- 3. 删除旧的 (job_id, node_id) 唯一键，改为 (job_id, firing_time)
--    旧唯一键会让"同一 Job 的第二次触发派给同一节点"直接插入失败。
ALTER TABLE job_assignments DROP INDEX uk_job_node;

-- 说明：升级前遗留的行 firing_time 默认 0，同一 Job 的多行会互相撞唯一键。
-- 这些行属于旧模型（一个 Job 一行、状态被打断也无从恢复），执行前建议清理：
--   DELETE FROM job_assignments WHERE status IN (0, 1);
--   DELETE ja FROM job_assignments ja
--     JOIN (SELECT job_id, MAX(assignment_id) keep_id FROM job_assignments GROUP BY job_id) k
--       ON k.job_id = ja.job_id AND ja.assignment_id <> k.keep_id;
ALTER TABLE job_assignments
    ADD UNIQUE KEY uk_job_firing (job_id, firing_time);

-- 4. 回收扫描按状态与租约时间过滤
ALTER TABLE job_assignments
    ADD INDEX idx_status_assigned (status, assigned_at),
    ADD INDEX idx_status_claimed (status, claimed_at);
