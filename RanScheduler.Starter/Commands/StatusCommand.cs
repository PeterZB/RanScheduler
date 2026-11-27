using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using RanScheduler.Starter.Services;
using RanScheduler.Starter.Tools;
using System;
using System.Threading.Tasks;

namespace RanScheduler.Starter.Commands
{
    public static class StatusCommand
    {
        public static async Task ExecuteAsync(EngineRunMode mode, string? configPath = null)
        {
            string modeLabel = mode.ToString().ToLowerInvariant();

            var (running, pid) = EngineProcessManager.IsRunning(modeLabel);
            if (!running)
            {
                Console.WriteLine($"⚪ Engine '{modeLabel}' is not running.");
                return;
            }

            int? adminPort = null;
            try
            {
                string resolvedConfigPath = ConfigTool.ResolveConfigPath(mode, configPath);
                adminPort = EngineProcessManager.GetAdminPort(resolvedConfigPath);
            }
            catch { }

            if (adminPort.HasValue)
            {
                using var client = new AdminGrpcClient("localhost", adminPort.Value);
                var status = await client.GetStatusAsync();
                if (status != null)
                {
                    Console.WriteLine($"🟢 Engine '{modeLabel}' is running (PID: {pid})");
                    Console.WriteLine($"   Node ID:      {status.NodeId}");
                    Console.WriteLine($"   Role:         {status.NodeRole}");
                    Console.WriteLine($"   State:        {status.EngineState}");
                    Console.WriteLine($"   Uptime:       {status.UptimeSeconds}s");
                    Console.WriteLine($"   Jobs:         {status.RunningJobs}/{status.TotalJobs}");
                    return;
                }
            }

            Console.WriteLine($"🟡 Engine '{modeLabel}' process is running (PID: {pid}), but Admin gRPC is not responding.");
        }
    }
}
