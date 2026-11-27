using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public class BaseJobExecuteContext : IJobExecuteContext
    {
        public long JobId { get; set; }

        public string JobName { get; set; }
        public string JobCron { get; set; }
        public int JobRetry { get; set; }

        /// <summary>
        /// 本次执行的取消令牌；未显式传入时为 <see cref="CancellationToken.None"/>。
        /// </summary>
        public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

        public BaseJobExecuteContext(long jobId, string jobName,int Retry,string jobCron, CancellationToken cancellationToken = default)
        {
            JobId = jobId;
            JobName = jobName;
            JobRetry = Retry;
            JobCron = jobCron;
            CancellationToken = cancellationToken;

        }
    }
}
