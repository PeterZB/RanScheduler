using RanScheduler.Core.Log;
using RanScheduler.Job;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    public class EngineContext
    {
        internal static ConcurrentDictionary<string, IJob> JobData = new ConcurrentDictionary<string, IJob>();
        internal static bool AddJob(IJob job)
        {
            if (JobData.Count >= 100) return false;
            var result = JobData.AddOrUpdate(job.JobId.ToString(), job, (k, v) => job);
            if (result != null)
            {
                LoggerManager.LogSystem(LogLevel.Information,$"Job {result.JobName} was added!");
                return true;
            }
            return false;
        }
        internal static bool RemoveJob(IJob job)
        {
            IJob _job;
            if (JobData.TryRemove(job.JobId.ToString(), out _job))
            {
                LoggerManager.LogSystem(LogLevel.Information,$"Job {_job.JobName} was removed!");
                return true;
            }
            return false;
        }
        internal static bool RemoveJob(long jobId)
        {
            IJob _job;
            if (JobData.TryRemove(jobId.ToString(), out _job))
            {
                LoggerManager.LogSystem(LogLevel.Information,$"Job {_job.JobName} was removed!");
                return true;
            }
            return false;
        }
        internal static bool UpdateJob(IJob job)
        {
            var result = JobData.AddOrUpdate(job.JobId.ToString(), job, (k, v) => job);
            if (result != null)
            {
                LoggerManager.LogSystem(LogLevel.Information,$"Job {result.JobName} was updated!");
                return true;
            }
            return false;
        }
    }
}
