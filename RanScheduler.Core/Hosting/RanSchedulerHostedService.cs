using Microsoft.Extensions.Hosting;

namespace RanScheduler.Core.Hosting;

/// <summary>
/// 把引擎挂到 ASP.NET Core/Generic Host 的生命周期上。
/// </summary>
internal sealed class RanSchedulerHostedService : IHostedService
{
    private readonly IRanScheduler _scheduler;
    private readonly RanSchedulerOptions _options;

    public RanSchedulerHostedService(IRanScheduler scheduler, RanSchedulerOptions options)
    {
        _scheduler = scheduler;
        _options = options;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return _options.AutoStart
            ? _scheduler.StartAsync(cancellationToken)
            : Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return _scheduler.StopAsync(cancellationToken);
    }
}
