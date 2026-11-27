-- 给 RanTimeJob 补一列版本钉选：JobAssemblyHash（内容哈希），NULL 表示跟随存储里的当前版本。
--
-- 背景：DLL 任务原先只记程序集名（JobAddress），引擎每次都取"存储里当前的那一份"，
-- 于是往存储里传一个新版本 = 所有引用该程序集的任务立刻换行为，既不能钉选也不能回滚。
-- 现在任务行可以记下具体版本（存储按内容寻址，{assemblyName}/{hash}.dll），
-- 钉选之后传新版本不影响它；回滚就是把这一列改回旧哈希。
--
-- 引擎启动时 CodeFirst（RanScheduler.Core/Db/DbInit.cs 的 InitTables）会补上这一列，
-- 已经重启过引擎的库不需要再执行本脚本；它给的是"不重启也能先补上"的路径。
--
-- 幂等性：可重复执行（先查 information_schema 再决定是否 ALTER）。

SET @column_exists := (
    SELECT COUNT(*)
    FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'RanTimeJob'
      AND COLUMN_NAME = 'JobAssemblyHash'
);

SET @ddl := IF(@column_exists = 0,
    'ALTER TABLE `RanTimeJob` ADD COLUMN `JobAssemblyHash` VARCHAR(64) NULL COMMENT ''钉选的程序集版本（内容哈希），NULL=跟随当前版本''',
    'SELECT ''column RanTimeJob.JobAssemblyHash already exists'' AS note');

PREPARE stmt FROM @ddl;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;
