using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Job
{
    public interface IJobHandler
    {
        JobExecuteResult ExecuteJob(IJobExecuteContext Context);
    }
}
