-- 给任务列表补一个索引：状态过滤 + 按创建时刻倒序。
--
-- 症状：任务多起来之后 `GET /api/jobs` 变慢，`EXPLAIN` 是 type=ALL + Using filesort。
-- 原因：列表查询是 `WHERE JobStatus != 2 [AND JobStatus = ?] ORDER BY AddTime DESC, JobId DESC LIMIT`，
-- 而 RanTimeJob 上此前只有 JobId 的唯一索引，排序只能把符合条件的行全部取出来再排。
--
-- 引擎启动时 DbInit 也会建这个索引（见 RanScheduler.Core/Db/DbInit.cs 的 EnsureJobListIndex），
-- 已经重启过引擎的库不需要再手工执行本脚本；它给的是"不重启也能先补上"的路径。
--
-- 它帮不到任务名/载荷的搜索：那是 `LIKE '%…%'`，前导通配符让任何索引都失效，
-- 那条路径靠 WebAPI 侧把搜索串限制在 2–200 字符来控制代价。
--
-- 幂等性：脚本可重复执行（MySQL 8.0 不支持 CREATE INDEX IF NOT EXISTS，故用存在性判断）。

SET @index_exists := (
    SELECT COUNT(*)
    FROM information_schema.STATISTICS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'RanTimeJob'
      AND INDEX_NAME = 'idx_rantimejob_status_addtime'
);

SET @ddl := IF(@index_exists = 0,
    'CREATE INDEX `idx_rantimejob_status_addtime` ON `RanTimeJob` (`JobStatus`, `AddTime`)',
    'SELECT ''index idx_rantimejob_status_addtime already exists'' AS note');

PREPARE stmt FROM @ddl;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;
