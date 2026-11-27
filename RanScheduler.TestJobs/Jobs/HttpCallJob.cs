using RanScheduler.Job;
using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace RanScheduler.TestJobs.Jobs
{
    /// <summary>
    /// HTTP 调用 Job - 调用外部 API
    /// </summary>
    public class HttpCallJob : IJobHandler
    {
        private static readonly HttpClient _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        
        public JobExecuteResult ExecuteJob(IJobExecuteContext context)
        {
            try
            {
                // 示例：调用一个公开的测试 API
                var response = _httpClient.GetAsync("https://httpbin.org/get").Result;
                var content = response.Content.ReadAsStringAsync().Result;
                
                var message = $"[HttpCallJob] API call completed. Status: {response.StatusCode}, Length: {content.Length} chars";
                Console.WriteLine(message);
                
                return new JobExecuteResult
                {
                    IsSuccess = response.IsSuccessStatusCode,
                    ExecuteLog = message,
                    ExecuteResult = new { StatusCode = (int)response.StatusCode, ContentLength = content.Length }
                };
            }
            catch (Exception ex)
            {
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = $"[HttpCallJob] Failed: {ex.Message}",
                    ExecuteResult = null
                };
            }
        }
    }
}
