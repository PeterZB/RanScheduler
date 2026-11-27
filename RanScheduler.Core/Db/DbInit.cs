using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Db
{
    public static class DbInit
    {
        /// <summary>
        /// 建表入口：补齐引擎运行所需的全量表结构（Job / 日志 / HTTP Job 配置 / 集群表）。
        /// 幂等，可重复调用；由引擎启动时引导执行。
        /// </summary>
        public static void InitTables()
        {
            var db = DbFactory.GetClient();

            db.CodeFirst.InitTables(
                typeof(TimeJob),
                typeof(RunningLog),
                typeof(HttpJobConfigEntity),
                typeof(HttpJobAuthEntity),
                typeof(ClusterNodeEntity),
                typeof(ClusterLeaderLockEntity),
                typeof(JobAssignmentEntity)
                );

            EnsureJobIdIndex(db);
            EnsureJobAssignmentFiringIndex(db);
            EnsureJobListIndex(db);
        }

        /// <summary>
        /// 保证 RanTimeJob.JobId 唯一：删除/更新按 JobId 定位，重复行会导致删错或删不干净。
        /// 历史库存在重复 JobId 时建索引会失败，此处只记录告警，由运维清理后重试。
        /// </summary>
        private static void EnsureJobIdIndex(ISqlSugarClient db)
        {
            const string indexName = "uk_rantimejob_jobid";
            try
            {
                if (db.DbMaintenance.IsAnyIndex(indexName))
                {
                    return;
                }

                db.DbMaintenance.CreateIndex("RanTimeJob", new[] { nameof(TimeJob.JobId) }, indexName, true);
                LoggerManager.LogSystem(LogLevel.Information, $"[System] Created unique index {indexName} on RanTimeJob(JobId)");
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Could not create unique index {indexName} on RanTimeJob(JobId); remove duplicate JobId rows and restart. {ex.Message}", ex);
            }
        }

        /// <summary>
        /// 保证 job_assignments 的 (job_id, firing_time) 唯一：一行代表一个触发实例，
        /// 唯一键让"同一 occurrence 重复触发"退化为插入失败，而不是产生第二次派单。
        /// 历史库若残留同一 Job 的多行记录，建索引会失败，此处只记录告警，由运维清理后重试。
        /// </summary>
        private static void EnsureJobAssignmentFiringIndex(ISqlSugarClient db)
        {
            const string indexName = "uk_job_firing";
            try
            {
                if (db.DbMaintenance.IsAnyIndex(indexName))
                {
                    return;
                }

                db.DbMaintenance.CreateIndex("job_assignments", new[] { "job_id", "firing_time" }, indexName, true);
                LoggerManager.LogSystem(LogLevel.Information, $"[System] Created unique index {indexName} on job_assignments(job_id, firing_time)");
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Could not create unique index {indexName} on job_assignments(job_id, firing_time); remove duplicate rows and restart. {ex.Message}", ex);
            }
        }
        /// <summary>
        /// 保证任务列表的"按状态过滤 + 按创建时刻倒序"有索引可用。
        /// </summary>
        /// <remarks>
        /// 列表查询默认按创建时刻倒序、并常带一个状态过滤（<c>JobStatus = 0/1/3</c>）。
        /// 没有这个索引时 MySQL 要先扫完 <c>JobStatus != 2</c> 的行再排序。
        /// 它帮不到任务名/载荷的搜索：那是 <c>LIKE '%…%'</c>，前导通配符让任何索引都失效，
        /// 那一条靠 WebAPI 侧限定的搜索串长度（2–200 字符）控制代价。
        /// </remarks>
        private static void EnsureJobListIndex(ISqlSugarClient db)
        {
            const string indexName = "idx_rantimejob_status_addtime";
            try
            {
                if (db.DbMaintenance.IsAnyIndex(indexName))
                {
                    return;
                }

                db.DbMaintenance.CreateIndex("RanTimeJob", new[] { nameof(TimeJob.JobStatus), nameof(TimeJob.AddTime) }, indexName);
                LoggerManager.LogSystem(LogLevel.Information, $"[System] Created index {indexName} on RanTimeJob(JobStatus, AddTime)");
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Warning,
                    $"[System] Could not create index {indexName} on RanTimeJob(JobStatus, AddTime). {ex.Message}", ex);
            }
        }
    }
}
