using RanScheduler.Core.Engine;
using RanScheduler.Core.Log;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Test.Jobs
{
    public class TestJob
    {
        public static int attemptCount = 0;
        //public static SchedulerEngine engine = new SchedulerEngine();
        public static JobExecuteResult RetryTest1(IJobExecuteContext context)
        {
            LoggerManager.LogJob(LogLevel.Information, $"[Job] JobId:{context.JobId} JobName:{context.JobName} Executed at {DateTime.Now:HH:mm:ss.fff}",context.JobId);             
            attemptCount++;
            if (attemptCount < 4)
            {
                throw new InvalidOperationException("Test1 Simulated Failure");
            }
            return new JobExecuteResult() { IsSuccess = true, ExecuteLog = "nothing", ExecuteResult = context };
        }
        public JobExecuteResult RetryTest2(IJobExecuteContext context)
        {
            LoggerManager.LogJob(LogLevel.Information, $"[Job] JobId:{context.JobId} JobName:{context.JobName} Executed at {DateTime.Now:HH:mm:ss.fff}",context.JobId); 
            attemptCount++;
            if (attemptCount < 4)
            {
                throw new InvalidOperationException("Test2 Simulated Failure");
            }
            return new JobExecuteResult() { IsSuccess = true, ExecuteLog = "nothing", ExecuteResult = context };
        }
        public JobExecuteResult MetricsAction(IJobExecuteContext context)
        {
            // 获取性能指标
            //var metrics = engine.GetMetrics();
            //Console.WriteLine($"\nPerformance Metrics:");
            //Console.WriteLine($"Total Tasks: {metrics.TotalTasks}");
            //Console.WriteLine($"Success Rate: {metrics.SuccessRate:P2}");
            //Console.WriteLine($"Average Execution Time: {metrics.AverageExecutionTimeMs}ms");
            //Console.WriteLine($"Current Concurrency: {metrics.CurrentConcurrency}/{SchedulerEngine.Config.Job.MaxConcurrency}");
            return new JobExecuteResult() { IsSuccess = true, ExecuteLog = "metrics", ExecuteResult = context };
        }
    }
}
