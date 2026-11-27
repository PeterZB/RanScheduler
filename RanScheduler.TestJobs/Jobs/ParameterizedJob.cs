using RanScheduler.Job;
using System;
using System.Text.Json;

namespace RanScheduler.TestJobs.Jobs
{
    /// <summary>
    /// 参数化 Job - 演示如何使用 JobData 传递参数
    /// </summary>
    public class ParameterizedJob : IJobHandler
    {
        public JobExecuteResult ExecuteJob(IJobExecuteContext context)
        {
            try
            {
                // 从 context 或 JobData 获取参数
                // 注意：实际使用时，参数可以通过数据库中的 JobData 字段传递
                var parameters = new
                {
                    TargetDirectory = "C:\\Temp",
                    FilePattern = "*.log",
                    MaxAgeDays = 7
                };
                
                Console.WriteLine($"[ParameterizedJob] Starting with parameters:");
                Console.WriteLine($"  TargetDirectory: {parameters.TargetDirectory}");
                Console.WriteLine($"  FilePattern: {parameters.FilePattern}");
                Console.WriteLine($"  MaxAgeDays: {parameters.MaxAgeDays}");
                
                // 模拟执行任务
                int filesProcessed = SimulateCleanup(parameters.TargetDirectory, parameters.FilePattern, parameters.MaxAgeDays);
                
                var message = $"[ParameterizedJob] Cleaned up {filesProcessed} files from {parameters.TargetDirectory}";
                Console.WriteLine(message);
                
                return new JobExecuteResult
                {
                    IsSuccess = true,
                    ExecuteLog = message,
                    ExecuteResult = new { FilesProcessed = filesProcessed, Parameters = parameters }
                };
            }
            catch (Exception ex)
            {
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = $"[ParameterizedJob] Failed: {ex.Message}",
                    ExecuteResult = null
                };
            }
        }
        
        private int SimulateCleanup(string directory, string pattern, int maxAgeDays)
        {
            // 模拟清理文件
            Console.WriteLine($"  Scanning {directory} for {pattern} files older than {maxAgeDays} days...");
            Thread.Sleep(100); // 模拟处理时间
            return 42; // 模拟处理了 42 个文件
        }
    }
}
