using System.Net.Http.Json;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Notifications;

/// <summary>
/// 任务最终失败的 Webhook 通知：只在重试全部用尽后发送一次。
/// 发送失败只记日志，不影响调度主流程；失败路径最多等 5 秒保证进程退出前尽量送达。
/// </summary>
public static class FailureNotifier
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static async Task NotifyFailureAsync(TimeJob job, string error, int attempts)
    {
        var url = SchedulerEngine.Config?.Job?.FailureWebhookUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            await Client.PostAsJsonAsync(url, new
            {
                jobId = job.JobId,
                jobName = job.JobName,
                attempts,
                error,
                timestamp = DateTimeOffset.UtcNow
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Warning,
                $"[Notify] failure webhook for Job {job.JobId} could not be delivered: {ex.Message}", ex);
        }
    }
}
