using RanScheduler.Job;
using System;

namespace RanScheduler.TestJobs.Jobs
{
    /// <summary>
    /// 随机失败 Job - 用于测试重试机制
    /// 有 50% 的概率失败
    /// </summary>
    public class RandomFailJob : IJobHandler
    {
        private static readonly Random _random = new Random();
        private static int _executionCount = 0;
        
        public JobExecuteResult ExecuteJob(IJobExecuteContext context)
        {
            _executionCount++;
            var attempt = _executionCount;
            
            Console.WriteLine($"[RandomFailJob] Attempt #{attempt} for Job {context.JobId}");
            
            // 50% 概率失败
            if (_random.Next(2) == 0)
            {
                var errorMsg = $"[RandomFailJob] Failed on attempt #{attempt} (simulated failure)";
                Console.WriteLine(errorMsg);
                
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = errorMsg,
                    ExecuteResult = null
                };
            }
            
            var successMsg = $"[RandomFailJob] Succeeded on attempt #{attempt}";
            Console.WriteLine(successMsg);
            
            return new JobExecuteResult
            {
                IsSuccess = true,
                ExecuteLog = successMsg,
                ExecuteResult = $"Success after {attempt} attempts"
            };
        }
    }
}
