using RanScheduler.Job;
using System;
using System.Diagnostics;

namespace RanScheduler.TestJobs.Jobs
{
    /// <summary>
    /// 计算密集型 Job - 模拟 CPU 密集型任务
    /// </summary>
    public class CpuIntensiveJob : IJobHandler
    {
        public JobExecuteResult ExecuteJob(IJobExecuteContext context)
        {
            var stopwatch = Stopwatch.StartNew();
            
            // 模拟 CPU 密集型计算（计算斐波那契数列）
            int n = 35; // 计算第 35 个斐波那契数
            long result = Fibonacci(n);
            
            stopwatch.Stop();
            
            var message = $"[CpuIntensiveJob] Job {context.JobId} calculated Fibonacci({n}) = {result} in {stopwatch.ElapsedMilliseconds}ms";
            
            Console.WriteLine(message);
            return new JobExecuteResult
            {
                IsSuccess = true,
                ExecuteLog = message,
                ExecuteResult = result
            };
        }
        
        private long Fibonacci(int n)
        {
            if (n <= 1) return n;
            return Fibonacci(n - 1) + Fibonacci(n - 2);
        }
    }
}
