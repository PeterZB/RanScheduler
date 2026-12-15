using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Job;

namespace RanScheduler.Core.Hosting;

/// <summary>
/// Web 宿主中使用的调度服务。可以直接注入到 Controller、Minimal API 或其他服务里。
/// </summary>
public interface IRanScheduler
{
    /// <summary>
    /// 底层引擎实例。需要调用完整 IEngine API 时使用。
    /// </summary>
    IEngine Engine { get; }

    /// <summary>
    /// 引擎是否已启动。
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// 用代码注册一个进程内任务。任务只存在于当前进程，重启后需要重新添加。
    /// 返回引擎分配的 JobId。
    /// </summary>
    Task<long> AddJobAsync(
        string name,
        string cron,
        Func<IJobExecuteContext, JobExecuteResult> handler,
        Action<TimeJob>? configure = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 添加一个已经构造好的任务。宿主尚未启动时先暂存，启动后再写入引擎。
    /// </summary>
    Task AddJobAsync(IJob job, CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除任务。
    /// </summary>
    Task RemoveJobAsync(long jobId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 更新任务。
    /// </summary>
    Task UpdateJobAsync(IJob job, CancellationToken cancellationToken = default);

    /// <summary>
    /// 手动启动引擎；通常由宿主托管服务自动调用。
    /// </summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止引擎；宿主关闭时自动调用。
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}
