using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using RanScheduler.Starter.Commands;
using System;
using System.Threading.Tasks;

namespace RanScheduler.Starter.Commands
{
    public static class RestartCommand
    {
        public static async Task<bool> ExecuteAsync(EngineRunMode mode, string? configPath = null)
        {
            string modeLabel = mode.ToString().ToLowerInvariant();
            Console.WriteLine($"🔄 正在重启 {modeLabel} 模式引擎...");

            // 先停再启：未运行时 StopCommand 返回 false，不影响后续启动
            await StopCommand.ExecuteAsync(mode, configPath);
            await Task.Delay(2000);

            return await StartCommand.ExecuteAsync(mode, configPath);
        }
    }
}
