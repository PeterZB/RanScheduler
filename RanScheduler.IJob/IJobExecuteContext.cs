using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RanScheduler.Job
{
    public interface IJobExecuteContext
    {
        long JobId { get; }
        string JobName { get; }
        string JobCron { get; }
        int JobRetry { get; }

        /// <summary>
        /// 本次执行的取消令牌：任务体应在长耗时操作中观察它，超时或停机时及时退出。
        /// </summary>
        CancellationToken CancellationToken { get; }
    }
}
