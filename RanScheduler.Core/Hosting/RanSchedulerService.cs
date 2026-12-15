using System.Collections.Concurrent;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Cron;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Job;

namespace RanScheduler.Core.Hosting;

/// <summary>
/// 默认的 <see cref="IRanScheduler"/> 实现：包装引擎并管理启动前暂存的任务。
/// </summary>
public sealed class RanSchedulerService : IRanScheduler
{
    private readonly IEngine _engine;
    private readonly ConcurrentDictionary<long, IJob> _pendingJobs = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private volatile bool _started;
    private volatile bool _stopped;

    public RanSchedulerService(RanSchedulerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var config = ResolveConfig(options);
        if (!string.IsNullOrWhiteSpace(options.NodeName))
        {
            config.NodeName = options.NodeName;
        }

        _engine = CreateEngine(config);

        if (_engine is AbstractEngine abstractEngine)
        {
            abstractEngine.AutoInitDatabase = options.AutoInitializeDatabase;
            abstractEngine.EnableAdminService = options.EnableAdminService;
        }
    }

    public IEngine Engine => _engine;

    public bool IsRunning => _started && !_stopped;

    public async Task<long> AddJobAsync(
        string name,
        string cron,
        Func<IJobExecuteContext, JobExecuteResult> handler,
        Action<TimeJob>? configure = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Job name is required.", nameof(name));
        }
        if (string.IsNullOrWhiteSpace(cron) || !CronExpression.IsValidExpression(cron))
        {
            throw new ArgumentException($"Invalid cron expression: '{cron}'.", nameof(cron));
        }
        ArgumentNullException.ThrowIfNull(handler);

        var job = new TimeJob(NextJobId(), name, cron, handler);
        configure?.Invoke(job);

        await AddJobAsync(job, cancellationToken).ConfigureAwait(false);
        return job.JobId;
    }

    public async Task AddJobAsync(IJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        if (_stopped)
        {
            throw new InvalidOperationException("RanScheduler has already been stopped.");
        }

        if (job.JobId <= 0)
        {
            job.JobId = NextJobId();
        }

        // 宿主启动前先暂存；对 SingleDb/Cluster，建表发生在 StartAsync 里，
        // 此时直接写库可能遇到表不存在。
        if (!_started)
        {
            _pendingJobs[job.JobId] = job;
            return;
        }

        await _engine.AddJob(job).ConfigureAwait(false);
    }

    public async Task RemoveJobAsync(long jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_started)
        {
            _pendingJobs.TryRemove(jobId, out _);
            return;
        }

        if (_engine is AbstractEngine engine)
        {
            await engine.RemoveJob(jobId).ConfigureAwait(false);
            return;
        }

        throw new NotSupportedException("The registered engine does not support removing jobs by id.");
    }

    public async Task UpdateJobAsync(IJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        if (_stopped)
        {
            throw new InvalidOperationException("RanScheduler has already been stopped.");
        }

        if (!_started)
        {
            _pendingJobs[job.JobId] = job;
            return;
        }

        await _engine.UpdateJob(job).ConfigureAwait(false);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_started)
            {
                return;
            }
            if (_stopped)
            {
                throw new InvalidOperationException("RanScheduler has already been stopped.");
            }

            _engine.Start();
            _started = true;

            // 启动期间和启动前登记的任务都在这里补写。AddJobAsync 在 _started
            // 置位后直接走引擎，因此不会漏掉新任务。
            while (!_pendingJobs.IsEmpty)
            {
                foreach (var entry in _pendingJobs.ToArray())
                {
                    if (_pendingJobs.TryRemove(entry.Key, out var pending))
                    {
                        await _engine.AddJob(pending).ConfigureAwait(false);
                    }
                }
            }
        }
        catch
        {
            if (_started)
            {
                _started = false;
                try
                {
                    await _engine.StopAsync().ConfigureAwait(false);
                }
                catch
                {
                    // 保留原始启动异常
                }
            }
            throw;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_started)
            {
                _stopped = true;
                return;
            }

            await _engine.StopAsync().ConfigureAwait(false);
            _started = false;
            _stopped = true;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private static AppConfig ResolveConfig(RanSchedulerOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ConfigPath))
        {
            return ConfigurationLoader.LoadConfiguration(options.ConfigPath);
        }

        return options.Config ?? new AppConfig();
    }

    private static IEngine CreateEngine(AppConfig config)
    {
        return (EngineRunMode)config.Mode switch
        {
            EngineRunMode.Memory or EngineRunMode.SingleDb => new SchedulerEngine(config),
            EngineRunMode.Distributed => new ClusterEngine(config),
            _ => throw new ArgumentException($"Unsupported engine mode: {config.Mode}", nameof(config)),
        };
    }

    private static long NextJobId()
    {
        var baseId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return baseId * 100 + Random.Shared.Next(0, 100);
    }
}
