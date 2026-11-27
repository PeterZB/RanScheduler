-- RanTimeJob.AllowedNodes 放开非空约束的升级脚本（2026-09-12）
-- 适用：RanTimeJob 表由 SqlSugar CodeFirst 或旧版建表语句创建、且 AllowedNodes 为 NOT NULL 的库。
-- 全新安装不需要执行本脚本：实体已加 [SugarColumn(IsNullable = true)]，新生成的表就是可空列。
--
-- 变更要点：
--   实体把 AllowedNodes 声明为 string?，消费方 JobSyncService 也按"未设置(NULL)=允许在任何节点执行"处理，
--   但 SqlSugar 对引用类型默认生成 NOT NULL，DDL 与约定相反：
--   新建的表上 AddJob 插入 AllowedNodes 为空的任务会直接违反非空约束。
--
-- 执行前确认当前约束（MySQL）：
--   SHOW CREATE TABLE RanTimeJob;
-- 若已允许 NULL，说明库是由新实体建的，无需执行。

USE ran;

ALTER TABLE RanTimeJob
    MODIFY COLUMN AllowedNodes VARCHAR(255) NULL COMMENT '允许执行的节点，NULL=任意节点，逗号分隔如 node-01,node-02';

-- 历史行若被写成空串而非 NULL，语义一致（消费方按 IsNullOrEmpty 判断），无需回填。
