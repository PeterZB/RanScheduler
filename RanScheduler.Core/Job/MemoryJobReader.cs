using RanScheduler.Core.Engine;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public class MemoryJobReader : IJobReader
    {
        public IEnumerable<IJob> ReadJobs(int count, long nearTime)
        {
            return EngineContext.JobData
                .Where(x => x.Value.NextTriggerTime > 0 && x.Value.NextTriggerTime <= nearTime && x.Value.JobStatus == 0)
                .Take(count)
                .Select(x => x.Value)
                .ToList();
        }

        public IJob? GetJobById(long jobId)
        {
            if (EngineContext.JobData.TryGetValue(jobId.ToString(), out var job))
            {
                return job;
            }
            return null;
        }
    }
}
