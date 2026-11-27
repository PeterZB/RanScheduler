using RanScheduler.Core.Cron;
using RanScheduler.Core.Db;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.RanTask;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Util
{
    public static class JobExtensions
    {
        public static void RefreshNext(this IJob job, DateTimeOffset fromTime)
        {
            var cron = new CronExpression(job.JobCron);
            DateTimeOffset? nextValidTime = cron.GetNextValidTimeAfter(fromTime);
            if (nextValidTime.HasValue)
            {
                job.LastTriggerTime = job.NextTriggerTime;
                job.NextTriggerTime = nextValidTime.Value.GetMiliSeconds();
                // 展示用的字符串一律按服务器本地时区给出：cron 计算返回的是同一时刻的 UTC 表示，
                // 直接 ToString() 会带上 +00:00，CLI/日志里看就是"比本地慢 8 小时"
                job.NextReadableTriggerTime = nextValidTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            }
            //schedule no more
            else
            {
                job.JobTriggerStatus = 0;
                job.NextTriggerTime = 0;
            }
            //update time
            job.UpdateTime = DateTime.UtcNow.ToLocalTime();
            // 集群按 UpdatedAt 做增量同步：调度推进必须 bump，否则新触发时间不会传播到其他节点
            if (job is TimeJob timeJob)
            {
                timeJob.UpdatedAt = DateTime.UtcNow;
            }
        }
    }
}
