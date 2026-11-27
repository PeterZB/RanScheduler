using RanScheduler.Core.Db;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Log;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public class DbJobReader : IJobReader
    {
        /// <summary>
        /// 读取到期任务。
        /// </summary>
        /// <param name="count">单次读取上限</param>
        /// <param name="nearTime">预读窗口的右边界（毫秒时间戳）</param>
        /// <returns>窗口内已到期的任务</returns>
        /// <remarks>
        /// 只取 <c>JobStatus == 0</c>：3 表示"只运行一次且已执行完"，是终态，
        /// 取回来也没有任何分支会调度它，只会让每轮扫描多一次无用的行读取。
        /// </remarks>
        public IEnumerable<IJob> ReadJobs(int count, long nearTime)
        {
            try
            {
                using var db = DbFactory.GetClient();
                if (db == null) return Enumerable.Empty<IJob>();
                var jobList = db.Queryable<TimeJob>()
                    .Where(x => x.NextTriggerTime > 0 && x.NextTriggerTime <= nearTime && x.JobStatus == 0 && x.JobSourceType != JobType.Memory).Take(count).ToList();
            
                foreach (var job in jobList)
                {
                    if (job.Func == null && EngineContext.JobData.TryGetValue(job.JobId.ToString(), out IJob? localJob))
                    {
                        if (localJob is TimeJob localTimeJob && localTimeJob.Func != null)
                        {
                            job.Func = localTimeJob.Func;
                            LoggerManager.LogSystem(LogLevel.Information,$"Job {job.JobId} Func restored from local definition");
                        }
                    }
                }
                
                LoggerManager.LogSystem(LogLevel.Debug,$"[System] load {jobList.Count()} jobs from database.");
                return jobList;
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,"[System] load jobs from database failed, reason:" + ex.ToString());
                throw;
            }
        }
        
        public IJob? GetJobById(long jobId)
        {
            try
            {
                using var db = DbFactory.GetClient();
                if (db == null) return null;
                var jobList = db.Queryable<TimeJob>()
                    .Where(x => x.JobId == jobId)
                    .Take(1)
                    .ToList();
                var job = jobList.FirstOrDefault();
                if (job != null && job.Func == null && EngineContext.JobData.TryGetValue(job.JobId.ToString(), out IJob? localJob))
                {
                    if (localJob is TimeJob localTimeJob && localTimeJob.Func != null)
                    {
                        job.Func = localTimeJob.Func;
                        LoggerManager.LogSystem(LogLevel.Information,$"Job {job.JobId} Func restored from local definition");
                    }
                }
                
                return job;
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"load job {jobId} from database failed, reason:" + ex.ToString());
                return null;
            }
        }
    }
}
