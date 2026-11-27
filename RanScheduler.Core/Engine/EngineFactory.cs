using RanScheduler.Core.Config;

namespace RanScheduler.Core.Engine;

public static class EngineFactory
{
    public static IEngine CreateEngine(EngineRunMode mode, string configPath = "")
    {
        return mode switch
        {
            EngineRunMode.Memory => new SchedulerEngine(configPath),
            EngineRunMode.SingleDb => new SchedulerEngine(configPath),
            EngineRunMode.Distributed => new Cluster.ClusterEngine(configPath),
            _ => throw new ArgumentException($"Unsupported engine mode: {mode}")
        };
    }

    public static IEngine CreateEngine(string configPath = "")
    {
        var config = ConfigurationLoader.LoadConfiguration<AppConfig>(
            string.IsNullOrEmpty(configPath) ? "schedule.yaml" : configPath);
        var mode = (EngineRunMode)(config?.Mode ?? 0);
        return CreateEngine(mode, configPath);
    }
}
