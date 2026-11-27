using RanScheduler.Core.Job;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Db
{
    public static class DbSync
    {
        public static async Task AddJob(TimeJob job)
        {
            if (job == null) return;
            if (job.Func != null)
            {
                //func name
                job.JobFuncName = job.Func.Method.Name;
                //job address / dll path
                job.JobAddress = job.Func.Method.DeclaringType.Assembly.Location;
            }

            using var db = DbFactory.GetClient();
            var existing = await db.Queryable<TimeJob>().Where(it => it.JobId == job.JobId).FirstAsync();
            if (existing != null)
            {
                await UpdateJob(job);
            }
            else
            {
                await db.Insertable<TimeJob>(job).ExecuteCommandAsync();
            }
        }

        public static async Task RemoveJob(long jobId)
        { 
            if (jobId == 0) return;
            // 按业务主键 JobId 删除：keyId 是自增主键，与 JobId 含义不同，用 In(jobId) 会删错行
            using var db = DbFactory.GetClient();
            if (db == null) return;
            await db.Deleteable<TimeJob>().Where(it => it.JobId == jobId).ExecuteCommandAsync();
        }

        public static async Task UpdateJob(TimeJob job)
        {
            using var db = DbFactory.GetClient();
            if (db == null) return;
            await db.Updateable<TimeJob>(job).Where(it => it.JobId == job.JobId).ExecuteCommandAsync();
        }

        public static async Task UpdateJob(IEnumerable<TimeJob> jobs)
        {
            foreach (var job in jobs)
            {
                await UpdateJob(job);
            }
        }

        /// <summary>
        /// 只回写调度推进字段：整行覆盖会抹掉并发编辑（暂停、改 cron），且可能用陈旧快照覆盖新数据。
        /// </summary>
        /// <remarks>
        /// <c>UpdatedAt</c> 必须在回写列内：JobSyncService 以 <c>UpdatedAt &gt; _lastSyncTime</c> 做增量同步，
        /// 漏掉它会让调度推进永远传播不到其他节点。
        /// </remarks>
        public static void UpdateJobSync(IEnumerable<TimeJob> jobs)
        {
            using var db = DbFactory.GetClient();
            if (db == null) return;
            foreach (var job in jobs)
            {
                db.Updateable<TimeJob>()
                    .SetColumns(it => new TimeJob
                    {
                        NextTriggerTime = job.NextTriggerTime,
                        NextReadableTriggerTime = job.NextReadableTriggerTime,
                        LastTriggerTime = job.LastTriggerTime,
                        JobTriggerStatus = job.JobTriggerStatus,
                        UpdateTime = job.UpdateTime,
                        UpdatedAt = job.UpdatedAt
                    })
                    .Where(it => it.JobId == job.JobId)
                    .ExecuteCommand();
            }
        }
    }
}
