using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using RanScheduler.Starter.Services;
using RanScheduler.Starter.Tools;
using System;
using System.Threading.Tasks;

namespace RanScheduler.Starter.Commands
{
    public static class StopCommand
    {
        public static async Task<bool> ExecuteAsync(EngineRunMode mode, string? configPath = null)
        {
            string modeLabel = mode.ToString().ToLowerInvariant();

            var (running, pid) = EngineProcessManager.IsRunning(modeLabel);
            if (!running)
            {
                Console.WriteLine($"⚠️ Engine '{modeLabel}' is not running.");
                return false;
            }

            int? adminPort = null;
            try
            {
                string resolvedConfigPath = ConfigTool.ResolveConfigPath(mode, configPath);
                adminPort = EngineProcessManager.GetAdminPort(resolvedConfigPath);
            }
            catch { }

            Console.WriteLine($"🛑 正在停止 {modeLabel} 模式引擎 (PID: {pid})...");

            bool stopped = await EngineProcessManager.StopAsync(modeLabel, adminPort);
            if (stopped)
            {
                Console.WriteLine($"✅ 引擎已停止。");
                return true;
            }
            else
            {
                Console.WriteLine($"❌ 停止引擎失败。");
                return false;
            }
        }
    }
}
