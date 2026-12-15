using Microsoft.Extensions.DependencyInjection;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;

namespace RanScheduler.Core.Hosting;

/// <summary>
/// ASP.NET Core / Generic Host 集成入口。
/// </summary>
public static class RanSchedulerServiceCollectionExtensions
{
    /// <summary>
    /// 注册一个默认的内存模式引擎；任务通过 <see cref="IRanScheduler"/> 用代码添加。
    /// </summary>
    public static IServiceCollection AddRanScheduler(this IServiceCollection services)
    {
        return services.AddRanScheduler(_ => { });
    }

    /// <summary>
    /// 注册 RanScheduler，并按回调配置模式、数据库或集群参数。
    /// </summary>
    public static IServiceCollection AddRanScheduler(
        this IServiceCollection services,
        Action<RanSchedulerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        EnsureNotRegistered(services);

        var options = new RanSchedulerOptions();
        configure(options);

        services.AddSingleton(options);
        services.AddSingleton<IRanScheduler, RanSchedulerService>();
        services.AddSingleton<IEngine>(provider => provider.GetRequiredService<IRanScheduler>().Engine);
        services.AddHostedService<RanSchedulerHostedService>();
        return services;
    }

    /// <summary>
    /// 用现成的 <see cref="AppConfig"/> 注册 RanScheduler。
    /// </summary>
    public static IServiceCollection AddRanScheduler(
        this IServiceCollection services,
        AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return services.AddRanScheduler(options => options.Config = config);
    }

    /// <summary>
    /// 从 YAML 配置注册 RanScheduler。路径可以是绝对路径或相对当前工作目录的路径。
    /// </summary>
    public static IServiceCollection AddRanScheduler(
        this IServiceCollection services,
        string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            throw new ArgumentException("Configuration path is required.", nameof(configPath));
        }

        return services.AddRanScheduler(options => options.ConfigPath = configPath);
    }

    private static void EnsureNotRegistered(IServiceCollection services)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(IRanScheduler))
            {
                throw new InvalidOperationException(
                    "AddRanScheduler() has already been called on this service collection.");
            }
        }
    }
}
