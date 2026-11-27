using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public interface IJobReader
    {
        IEnumerable<IJob> ReadJobs(int count, long nearTime);
        IJob? GetJobById(long jobId);
    }
}
