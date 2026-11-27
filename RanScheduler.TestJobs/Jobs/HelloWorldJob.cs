using RanScheduler.Job;
using System;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace RanScheduler.TestJobs.Jobs
{
    /// <summary>
    /// 简单的 Hello World Job
    /// </summary>
    public class HelloWorldJob : IJobHandler
    {
        public JobExecuteResult ExecuteJob(IJobExecuteContext context)
        {
            // 构建标记写进日志与结果两处：版本钉选/回滚的回归靠它区分"这次执行的是哪一份程序集"
            var buildTag = typeof(HelloWorldJob).Assembly
                .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "BuildTag")?.Value ?? "local";
            var message = $"[HelloWorldJob] Job {context.JobId} ({context.JobName}) executed at " +
                          $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} (build {buildTag})";

            Console.WriteLine(message);

            return new JobExecuteResult
            {
                IsSuccess = true,
                ExecuteLog = message,
                ExecuteResult = $"Hello World! (RanScheduler.TestJobs build {buildTag})"
            };
        }
    }
}
