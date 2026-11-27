using RanScheduler.Job;
using System;
using System.IO;
using System.Threading;

namespace RanScheduler.TestJobs.Jobs
{
    /// <summary>
    /// 数据处理器 Job - 模拟文件/数据处理任务
    /// </summary>
    public class DataProcessingJob : IJobHandler
    {
        public JobExecuteResult ExecuteJob(IJobExecuteContext context)
        {
            try
            {
                var startTime = DateTime.Now;
                
                // 模拟数据处理
                int recordCount = ProcessRecords(1000);
                
                // 模拟生成报告文件
                var reportPath = GenerateReport(recordCount);
                
                var duration = DateTime.Now - startTime;
                var message = $"[DataProcessingJob] Processed {recordCount} records in {duration.TotalSeconds:F2}s. Report: {reportPath}";
                
                Console.WriteLine(message);
                
                return new JobExecuteResult
                {
                    IsSuccess = true,
                    ExecuteLog = message,
                    ExecuteResult = new { RecordCount = recordCount, ReportPath = reportPath, Duration = duration }
                };
            }
            catch (Exception ex)
            {
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = $"[DataProcessingJob] Failed: {ex.Message}",
                    ExecuteResult = null
                };
            }
        }
        
        private int ProcessRecords(int count)
        {
            // 模拟处理记录
            int processed = 0;
            for (int i = 0; i < count; i++)
            {
                // 模拟处理时间
                Thread.Sleep(1);
                processed++;
            }
            return processed;
        }
        
        private string GenerateReport(int recordCount)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "RanScheduler", "Reports");
            Directory.CreateDirectory(tempDir);
            
            var reportPath = Path.Combine(tempDir, $"report_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            File.WriteAllText(reportPath, $"Report generated at {DateTime.Now}\nRecords processed: {recordCount}\n");
            
            return reportPath;
        }
    }
}
