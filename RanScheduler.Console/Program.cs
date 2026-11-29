// See https://aka.ms/new-console-template for more information
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using RanScheduler.Core.Log.Provider;
using RanScheduler.Core.PlugIn;
using RanScheduler.Job;
using RanScheduler.SerilogProvider;
using Serilog;

// 解析命令行参数
string configPath = "schedule.yaml";
bool validateOnly = false;
bool seedDemoJobs = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        // 支持 --config 或 -c 参数
        case "--config":
        case "-c":
            if (i + 1 < args.Length)
            {
                configPath = args[++i];
            }
            break;
        // 只校验配置：加载并验证后立即退出，不启动引擎
        case "--validate-only":
            validateOnly = true;
            break;
        // 显式播种内置演示任务（默认关闭，避免污染真实库）
        case "--seed-demo":
            seedDemoJobs = true;
            break;
    }
}


// 加载配置（带验证）
AppConfig? config;
try
{
    config = ConfigurationLoader.LoadConfiguration(configPath);

    // 节点显示名：单机/内存模式没有 cluster.node_id，用配置文件名顶上，
    // 让 rs status 里显示运维认得的名字而不是 "single-node"（分布式模式仍以 cluster.node_id 为准）
    if (config != null && string.IsNullOrWhiteSpace(config.NodeName))
    {
        config.NodeName = Path.GetFileNameWithoutExtension(configPath);
    }
}
catch (ConfigurationException)
{
    // 配置验证错误已经通过 LoggerManager 输出
    Console.WriteLine("\nConfiguration validation failed. Exiting in 3 seconds...");
    await Task.Delay(3000);
    Environment.Exit(1);
    return;
}

catch (Exception ex)
{
    Console.WriteLine($"Failed to load configuration: {ex.Message}");
    Console.WriteLine("\nExiting in 3 seconds...");
    await Task.Delay(3000);
    Environment.Exit(1);
    return;
}

// 仅校验配置：不注册日志提供程序、不连库、不启动引擎
if (validateOnly)
{
    Console.WriteLine($"Configuration is valid: {configPath}");
    return;
}

// 首先注册控制台日志提供程序，以便在配置加载前可以输出日志
//PluginManager.RegisterLogProvider(new ConsoleLogProvider());
// 配置并注册 Serilog（可选，更高级的日志）
try
{
    var serilogOptions = new SerilogOptions
    {
        MinimumLevel = LogLevel.Information,
        WriteToConsole = true,
        LogFilePath = "logs/ranscheduler-.log",
        RollingInterval = RollingInterval.Day,
        RetainedFileCountLimit = 7,
        WriteToMySql = true,
        MySqlConnectionString = config?.Db?.ConnStr,
        OutputTemplate = "[{Timestamp:HH:mm:ss.fff} {Level:u3}] {Message:lj}{NewLine}{Exception}"
    };

    PluginManager.RegisterLogProvider(new SerilogProvider(serilogOptions));
    LoggerManager.LogSystem(LogLevel.Information,$"[System] Serilog provider registered successfully");
}
catch (Exception ex)
{
    LoggerManager.LogSystem(LogLevel.Warning, $"[System] Failed to register Serilog provider: {ex.Message}");
    LoggerManager.LogSystem(LogLevel.Information,"[System] Continue with ConsoleLogProvider only");
}
var mode = (RanScheduler.Core.Engine.EngineRunMode)(config?.Mode ?? 0);

LoggerManager.LogSystem(LogLevel.Information,$"[System] Starting RanScheduler in {mode} mode");
LoggerManager.LogSystem(LogLevel.Information,$"[System] Using configuration: {configPath}");

// 根据模式创建引擎
IEngine engine = mode switch
{
    RanScheduler.Core.Engine.EngineRunMode.Memory or RanScheduler.Core.Engine.EngineRunMode.SingleDb => new SchedulerEngine(config),
    RanScheduler.Core.Engine.EngineRunMode.Distributed => new ClusterEngine(config),
    _ => UnsupportedMode(mode) 
};
IEngine UnsupportedMode(RanScheduler.Core.Engine.EngineRunMode mode)
{
    LoggerManager.LogSystem(LogLevel.Information, $"Unsupported mode: {mode}");
    throw new ArgumentException($"Unsupported mode: {mode}");
}


// 启动引擎
engine.Start();

// 添加测试任务
// 注意：在分布式模式下，所有节点都需要有相同的 Job 定义
// 只有 Leader 会调度任务，但 Workers 需要知道如何执行被分配的任务
// 演示任务默认不写入：它们会落进配置指向的真实库，需要时用 --seed-demo 显式打开
if (!seedDemoJobs)
{
    LoggerManager.LogSystem(LogLevel.Information,"Demo jobs are disabled (pass --seed-demo to seed the built-in test jobs).");
}
else if (mode == RanScheduler.Core.Engine.EngineRunMode.Distributed)
{
    // 集群模式：所有节点都添加相同的 Job
    // Leader 负责调度，Workers 负责执行被分配的任务
    LoggerManager.LogSystem(LogLevel.Information,"Adding test jobs (all nodes in cluster need job definitions)...");
    
    // 测试任务 1：每 10 秒执行
    var job1 = new TimeJob(
        jobId: 1001,
        jobName: "ClusterTestJob-1",
        jobCron: "0/10 * * * * ?",
        jobFunc: (context) =>
        {
            var nodeId = System.Environment.MachineName;
            LoggerManager.LogJob(LogLevel.Information, $"[Job] JobId:{context.JobId} JobName:{context.JobName} Executed at {DateTime.Now:HH:mm:ss.fff}",context.JobId);
            return new JobExecuteResult { IsSuccess = true, ExecuteLog = $"Executed on {nodeId}" };
        },
        jobRetry: 3
    );
    
    // 测试任务 2：每 15 秒执行
    var job2 = new TimeJob(
        jobId: 1002,
        jobName: "ClusterTestJob-2",
        jobCron: "0/15 * * * * ?",
        jobFunc: (context) =>
        {
            var nodeId = System.Environment.MachineName;
            LoggerManager.LogJob(LogLevel.Information, $"[Job] JobId:{context.JobId} JobName:{context.JobName} Executed at {DateTime.Now:HH:mm:ss.fff}",context.JobId);
            return new JobExecuteResult { IsSuccess = true, ExecuteLog = $"Executed on {nodeId}" };
        },
        jobRetry: 3
    );
    
    // 测试任务 3：每 20 秒执行
    var job3 = new TimeJob(
        jobId: 1003,
        jobName: "ClusterTestJob-3",
        jobCron: "0/20 * * * * ?",
        jobFunc: (context) =>
        {
            var nodeId = System.Environment.MachineName;
            LoggerManager.LogJob(LogLevel.Information, $"[Job] JobId:{context.JobId} JobName:{context.JobName} Executed at {DateTime.Now:HH:mm:ss.fff}",context.JobId);
            return new JobExecuteResult { IsSuccess = true, ExecuteLog = $"Executed on {nodeId}" };
        },
        jobRetry: 3
    );
    
    await engine.AddJob(job1);
    await engine.AddJob(job2);
    await engine.AddJob(job3);
    
    LoggerManager.LogSystem(LogLevel.Information,"3 test jobs added. Leader will schedule, Workers will execute.");
}
else if (mode == RanScheduler.Core.Engine.EngineRunMode.SingleDb || mode == RanScheduler.Core.Engine.EngineRunMode.Memory)
{
    // 单机/内存模式：添加常规测试任务
    var tempJob = new TimeJob(
        jobId: 123,
        jobName: "TestJob",
        jobCron: "0/5 * * * * ?",
        jobFunc: (context) =>
        {
            LoggerManager.LogJob(LogLevel.Information, $"[Job] JobId:{context.JobId} JobName:{context.JobName} Executed at {DateTime.Now:HH:mm:ss.fff}",context.JobId);
            return new JobExecuteResult { IsSuccess = true };
        },
        jobRetry: 3
    );
    
    await engine.AddJob(tempJob);
}

LoggerManager.LogSystem(LogLevel.Information,"RanScheduler started. Waiting for shutdown signal...");

// Use CancellationToken so the process survives stdin closure (e.g., when spawned by CLI)
var cts = new CancellationTokenSource();
Console.CancelKeyPress += (sender, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
AppDomain.CurrentDomain.ProcessExit += (sender, e) => cts.Cancel();

// 等两种信号：Ctrl+C（取消令牌）或 Admin 的 StopEngine（EngineShutdown）。
// 后者已经把引擎停了，这里跳过重复 StopAsync，直接让进程以 0 退出。
try
{
    await EngineShutdown.WaitAsync(cts.Token);
}
catch (OperationCanceledException)
{
    // Ctrl+C / 进程退出信号
}

LoggerManager.LogSystem(LogLevel.Information,"Stopping RanScheduler...");
if (!EngineShutdown.WasRequested)
{
    await engine.StopAsync();
}
LoggerManager.LogSystem(LogLevel.Information,"RanScheduler stopped.");
