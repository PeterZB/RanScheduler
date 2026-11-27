using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using RanScheduler.Starter.Commands;
using RanScheduler.Starter.Services;
using RanScheduler.Starter.Tools;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

var cts = new CancellationTokenSource();
EngineRunMode? currentMode = null;
string? currentConfigPath = null;

Console.CancelKeyPress += async (sender, e) =>
{
    e.Cancel = true;
    Console.WriteLine("\n⚠️ 收到 Ctrl+C，正在停止引擎...");
    await StopCurrentAsync();
    cts.Cancel();
};

// Parse initial command line
var options = CommandTool.Parse(args);

if (options.ShowHelp)
{
    CommandTool.PrintUsage();
    return 0;
}

if (options.Mode == null && string.IsNullOrWhiteSpace(options.ConfigPath))
{
    CommandTool.PrintUsage();
    Console.WriteLine();
    Console.WriteLine("❌ 错误: 必须指定运行模式 (--mode) 或配置文件路径 (--config)。");
    return 1;
}

// If --config is provided without --mode, infer the mode from the configuration content
EngineRunMode mode;
if (options.Mode.HasValue)
{
    mode = options.Mode.Value;
}
else
{
    mode = InferModeFromConfig(options.ConfigPath!);
}

currentMode = mode;
currentConfigPath = options.ConfigPath;

// Execute initial command
bool initialSuccess = await ExecuteCommandAsync(options.Command, mode, options.ConfigPath);

if (!initialSuccess || options.Command != "start")
{
    // For non-start commands, or failed start, exit
    return initialSuccess ? 0 : 1;
}

// Enter interactive shell
Console.WriteLine();
Console.WriteLine("RanScheduler Starter Shell");
Console.WriteLine("Commands: start [mode] [--config path], stop, restart, status, exit");
Console.WriteLine();

_ = Task.Run(() => ReadCommandsAsync(cts));

try
{
    await Task.Delay(Timeout.Infinite, cts.Token);
}
catch (TaskCanceledException)
{
    // Expected on shutdown
}

return 0;

async Task ReadCommandsAsync(CancellationTokenSource tokenSource)
{
    while (!tokenSource.IsCancellationRequested)
    {
        Console.Write("rs> ");
        var line = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(line)) continue;

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) continue;

        var cmd = parts[0].ToLowerInvariant();

        if (cmd == "exit" || cmd == "quit")
        {
            await StopCurrentAsync();
            tokenSource.Cancel();
            return;
        }

        if (cmd == "stop")
        {
            await StopCurrentAsync();
            continue;
        }

        if (cmd == "status")
        {
            if (currentMode.HasValue)
            {
                await StatusCommand.ExecuteAsync(currentMode.Value, currentConfigPath);
            }
            else
            {
                Console.WriteLine("❌ 当前没有关联的引擎模式。");
            }
            continue;
        }

        if (cmd == "restart")
        {
            if (currentMode.HasValue)
            {
                await RestartCommand.ExecuteAsync(currentMode.Value, currentConfigPath);
            }
            else
            {
                Console.WriteLine("❌ 当前没有关联的引擎模式。");
            }
            continue;
        }

        if (cmd == "start")
        {
            // Parse inline args like "start memory --config d:/x.yaml"
            var inlineOptions = CommandTool.Parse(parts);
            if (inlineOptions.Mode.HasValue)
            {
                currentMode = inlineOptions.Mode.Value;
            }
            if (!string.IsNullOrWhiteSpace(inlineOptions.ConfigPath))
            {
                currentConfigPath = inlineOptions.ConfigPath;
            }

            if (currentMode.HasValue)
            {
                await StartCommand.ExecuteAsync(currentMode.Value, currentConfigPath);
            }
            else
            {
                Console.WriteLine("❌ 请指定运行模式，例如: start memory");
            }
            continue;
        }

        Console.WriteLine($"❌ 未知命令: {cmd}. 可用: start, stop, restart, status, exit");
    }
}

async Task<bool> ExecuteCommandAsync(string command, EngineRunMode modeValue, string? configPath)
{
    return command.ToLowerInvariant() switch
    {
        "start" => await StartCommand.ExecuteAsync(modeValue, configPath),
        "stop" => await StopCommand.ExecuteAsync(modeValue, configPath),
        "restart" => await RestartCommand.ExecuteAsync(modeValue, configPath),
        "status" => await ExecuteStatusAsync(modeValue, configPath),
        _ => false
    };
}

async Task<bool> ExecuteStatusAsync(EngineRunMode modeValue, string? configPath)
{
    await StatusCommand.ExecuteAsync(modeValue, configPath);
    return true;
}

async Task StopCurrentAsync()
{
    if (currentMode.HasValue)
    {
        await StopCommand.ExecuteAsync(currentMode.Value, currentConfigPath);
    }
}

static EngineRunMode InferModeFromConfig(string configPath)
{
    // 以配置内容为准：按文件名推断会把 node1.yaml 之类的配置静默当成 Memory
    try
    {
        var config = ConfigurationLoader.LoadConfiguration(configPath);
        return (EngineRunMode)config.Mode;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"⚠️ 无法从配置内容推断运行模式（{ex.Message}），回退到文件名推断。");
        string fileName = Path.GetFileName(configPath).ToLowerInvariant();
        return fileName switch
        {
            "memory.yaml" => EngineRunMode.Memory,
            "single.yaml" => EngineRunMode.SingleDb,
            "cluster.yaml" => EngineRunMode.Distributed,
            _ => EngineRunMode.Memory
        };
    }
}
