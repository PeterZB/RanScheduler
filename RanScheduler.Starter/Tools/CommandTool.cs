using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RanScheduler.Starter.Tools
{
    public class CommandLineOptions
    {
        public string Command { get; set; } = "start";
        public EngineRunMode? Mode { get; set; }
        public string? ConfigPath { get; set; }
        public bool ShowHelp { get; set; }
    }

    public static class CommandTool
    {
        public static CommandLineOptions Parse(string[] args)
        {
            var options = new CommandLineOptions();

            if (args.Length == 0)
            {
                return options;
            }

            var list = args.ToList();

            // First argument might be a command or --help/-h
            var first = list[0].ToLowerInvariant();
            if (first == "-h" || first == "--help")
            {
                options.ShowHelp = true;
                return options;
            }

            if (IsCommand(first))
            {
                options.Command = first;
                list.RemoveAt(0);
            }

            // Parse remaining args
            for (int i = 0; i < list.Count; i++)
            {
                var arg = list[i].ToLowerInvariant();

                if (arg == "-h" || arg == "--help")
                {
                    options.ShowHelp = true;
                }
                else if ((arg == "-m" || arg == "--mode") && i + 1 < list.Count)
                {
                    if (Enum.TryParse<EngineRunMode>(list[i + 1], ignoreCase: true, out var mode))
                    {
                        options.Mode = mode;
                    }
                    i++;
                }
                else if ((arg == "-c" || arg == "--config") && i + 1 < list.Count)
                {
                    options.ConfigPath = list[i + 1];
                    i++;
                }
                else if (!arg.StartsWith("-") && options.Mode == null)
                {
                    // Bare mode value, e.g. "start memory"
                    if (Enum.TryParse<EngineRunMode>(list[i], ignoreCase: true, out var mode))
                    {
                        options.Mode = mode;
                    }
                }
            }

            return options;
        }

        public static bool TryParseMode(string[] args, out EngineRunMode mode, out string? errorMessage)
        {
            var options = Parse(args);
            mode = default;
            errorMessage = null;

            if (!options.Mode.HasValue)
            {
                errorMessage = "未指定运行模式。请使用 --mode <memory|single|cluster> 或 start <mode>。";
                return false;
            }

            mode = options.Mode.Value;
            return true;
        }

        private static bool IsCommand(string value)
        {
            return value switch
            {
                "start" or "stop" or "restart" or "status" or "help" => true,
                _ => false
            };
        }

        public static void PrintUsage()
        {
            Console.WriteLine("RanScheduler Starter");
            Console.WriteLine();
            Console.WriteLine("用法:");
            Console.WriteLine("  RanScheduler.Starter.exe [命令] [选项]");
            Console.WriteLine();
            Console.WriteLine("命令:");
            Console.WriteLine("  start     启动引擎（默认命令）");
            Console.WriteLine("  stop      停止引擎");
            Console.WriteLine("  restart   重启引擎");
            Console.WriteLine("  status    查看引擎状态");
            Console.WriteLine("  help      显示帮助");
            Console.WriteLine();
            Console.WriteLine("选项:");
            Console.WriteLine("  -m, --mode <模式>      指定运行模式 (memory, single, cluster)");
            Console.WriteLine("  -c, --config <路径>    指定自定义配置文件");
            Console.WriteLine("  -h, --help             显示帮助");
            Console.WriteLine();
            Console.WriteLine("示例:");
            Console.WriteLine("  RanScheduler.Starter.exe start --mode memory");
            Console.WriteLine("  RanScheduler.Starter.exe start memory");
            Console.WriteLine("  RanScheduler.Starter.exe start --mode single --config d:/config/single.yaml");
            Console.WriteLine("  RanScheduler.Starter.exe stop --mode memory");
            Console.WriteLine("  RanScheduler.Starter.exe restart memory");
            Console.WriteLine("  RanScheduler.Starter.exe status --mode memory");
            Console.WriteLine();
            Console.WriteLine("说明:");
            Console.WriteLine("  未指定 --config 时，程序会根据模式自动查找 config/<mode>.yaml。");
            Console.WriteLine("  启动后进入交互式 shell，可继续输入 start/stop/restart/status/exit。");
        }
    }
}
