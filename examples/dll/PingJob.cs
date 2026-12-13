using RanScheduler.Job;

namespace My.Jobs;

/// <summary>
/// 最小可用的 RanScheduler DLL 任务。
/// 添加任务时 handler 写：My.Jobs.PingJob::ExecuteJob
/// </summary>
public class PingJob : IJobHandler
{
    public JobExecuteResult ExecuteJob(IJobExecuteContext context)
    {
        var message = $"[PingJob] job={context.JobName} id={context.JobId} at {DateTime.Now:O}";

        Console.WriteLine(message);

        return new JobExecuteResult
        {
            IsSuccess = true,
            ExecuteLog = message,
            ExecuteResult = new
            {
                language = "csharp",
                jobId = context.JobId,
                jobName = context.JobName
            }
        };
    }
}
