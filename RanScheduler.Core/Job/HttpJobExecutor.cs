using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Log;
using RanScheduler.Job;
using SqlSugar;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace RanScheduler.Core.Job
{
    public class HttpJobExecutor
    {
        // 共享 HttpClient 实例，避免频繁创建导致端口耗尽（TCP_WAIT）
        private static readonly HttpClient _sharedClient = new HttpClient();
        
        private readonly ISqlSugarClient _db;
        private readonly HttpAuthManager _authManager;

        public HttpJobExecutor(ISqlSugarClient db)
        {
            _db = db;
            _authManager = new HttpAuthManager(db);
        }

        /// <summary>
        /// 执行一次 HTTP Job。
        /// </summary>
        /// <param name="job">Job 定义</param>
        /// <param name="cancellationToken">本次执行的取消令牌（停机或监管超时时触发）</param>
        /// <returns>执行结果；调用方的取消以 <see cref="OperationCanceledException"/> 上抛，请求自身超时返回失败结果</returns>
        public async Task<JobExecuteResult> ExecuteAsync(TimeJob job, CancellationToken cancellationToken = default)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // 1. 加载 HTTP 配置
                var config = await _db.Queryable<HttpJobConfigEntity>()
                    .FirstAsync(x => x.JobId == job.JobId);

                if (config == null)
                {
                    throw new InvalidOperationException($"HttpJob config not found for job {job.JobId}");
                }

                // 2. 构建请求（请求超时与调用方取消都走同一个令牌）
                var timeout = TimeSpan.FromSeconds(Math.Max(config.TimeoutSeconds, 5));
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeout);

                var request = new HttpRequestMessage(
                    new HttpMethod(config.Method),
                    config.Url);

                // 3. 添加默认 Headers
                if (!string.IsNullOrEmpty(config.Headers))
                {
                    var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(config.Headers);
                    foreach (var h in headers ?? new Dictionary<string, string>())
                    {
                        request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
                }

                // 4. 添加认证 Header（含懒刷新）
                var authHeader = await _authManager.GetAuthHeaderAsync(job.JobId);
                if (authHeader.HasValue)
                {
                    request.Headers.TryAddWithoutValidation(authHeader.Value.HeaderName, authHeader.Value.HeaderValue);
                }

                // 5. 添加 Body
                if (!string.IsNullOrEmpty(config.BodyTemplate))
                {
                    var body = ReplaceBodyVariables(config.BodyTemplate, job);
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                }

                LoggerManager.LogSystem(LogLevel.Information,$"[System] Sending {config.Method} {config.Url} for job {job.JobId}");
                var response = await _sharedClient.SendAsync(request, cts.Token);
                // 令牌贯通到读取响应体：服务端只回响应头、拖住 body 时也能被超时/停机中断
                var responseBody = await response.Content.ReadAsStringAsync(cts.Token);

                stopwatch.Stop();

                // 7. 构建结果
                var isSuccess = response.IsSuccessStatusCode;
                var log = $"[{response.StatusCode}] {responseBody.Substring(0, Math.Min(500, responseBody.Length))}";

                if (!isSuccess)
                {
                    LoggerManager.LogSystem(LogLevel.Warning,$"[System] Job {job.JobId} failed: {log}");
                }

                return new JobExecuteResult
                {
                    IsSuccess = isSuccess,
                    ExecuteLog = log,
                    ExecuteResult = responseBody
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 调用方取消（停机或监管超时）：交由上层按取消处理，不吞掉
                stopwatch.Stop();
                throw;
            }
            catch (OperationCanceledException ex)
            {
                // 仅请求自身超时：作为一次可重试的失败返回
                stopwatch.Stop();
                LoggerManager.LogSystem(LogLevel.Warning,$"[System] Job {job.JobId} HTTP request timed out after {ex.Message}");
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = $"HTTP request timed out: {ex.Message}",
                    ExecuteResult = null
                };
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                LoggerManager.LogSystem(LogLevel.Error,$"[System] Job {job.JobId} execution failed", ex);
                return new JobExecuteResult
                {
                    IsSuccess = false,
                    ExecuteLog = ex.Message,
                    ExecuteResult = null
                };
            }
        }

        private string ReplaceBodyVariables(string template, TimeJob job)
        {
            return template
                .Replace("{{JobId}}", job.JobId.ToString())
                .Replace("{{JobName}}", job.JobName)
                .Replace("{{TriggerTime}}", DateTime.UtcNow.ToString("O"));
        }
    }
}
