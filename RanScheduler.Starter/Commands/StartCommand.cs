using RanScheduler.Core.Config;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;
using RanScheduler.Starter.Services;
using RanScheduler.Starter.Tools;
using System;
using System.IO;
using System.Threading.Tasks;

namespace RanScheduler.Starter.Commands
{
    public static class StartCommand
    {
        public static async Task<bool> ExecuteAsync(EngineRunMode mode, string? configPath = null)
        {
            string modeLabel = mode.ToString().ToLowerInvariant();
            string resolvedConfigPath;

            try
            {
                resolvedConfigPath = ConfigTool.ResolveConfigPath(mode, configPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ {ex.Message}");
                return false;
            }

            // Check if already running
            var (running, pid) = EngineProcessManager.IsRunning(modeLabel);
            if (running)
            {
                Console.WriteLine($"⚠️ Engine '{modeLabel}' is already running (PID: {pid}).");
                return true;
            }

            if (!File.Exists(resolvedConfigPath))
            {
                Console.WriteLine($"❌ 配置文件不存在: {resolvedConfigPath}");
                return false;
            }

            // Validate configuration
            try
            {
                _ = ConfigurationLoader.LoadConfiguration(resolvedConfigPath);
            }
            catch (ConfigurationException)
            {
                Console.WriteLine($"❌ 配置文件校验失败。");
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"❌ 加载配置失败: {ex.Message}");
                return false;
            }

            Console.WriteLine($"✅ 配置文件: {resolvedConfigPath}");
            Console.WriteLine($"🚀 正在启动 {modeLabel} 模式引擎...");

            var process = EngineProcessManager.Start(resolvedConfigPath, modeLabel);
            if (process == null)
            {
                Console.WriteLine($"❌ 启动进程失败。");
                return false;
            }

            // Wait for gRPC admin service
            int? adminPort = EngineProcessManager.GetAdminPort(resolvedConfigPath);
            if (adminPort.HasValue)
            {
                Console.WriteLine($"⏳ 等待 Admin gRPC 服务就绪 (port {adminPort})...");
                bool ready = await WaitForReadyAsync(adminPort.Value, timeoutSeconds: 60);
                if (ready)
                {
                    Console.WriteLine($"✅ 引擎已启动并就绪 (PID: {process.Id}).");
                    return true;
                }
                else
                {
                    Console.WriteLine($"⚠️ 引擎进程已启动，但 Admin gRPC 服务未在 60 秒内就绪。");
                    // 就绪失败不能留下孤儿引擎：终止刚启动的进程树并清掉 PID 文件
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"   ⚠️ 终止进程失败，请手动检查 PID {process.Id}: {ex.Message}");
                    }
                    EngineProcessManager.DeletePidFile(modeLabel);
                    Console.WriteLine($"   已终止未就绪的引擎进程 (PID: {process.Id})。");
                    Console.WriteLine($"   请检查日志: logs/{modeLabel}.log");
                    return false;
                }
            }
            else
            {
                Console.WriteLine($"✅ 引擎进程已启动 (PID: {process.Id}).");
                return true;
            }
        }

        private static async Task<bool> WaitForReadyAsync(int adminPort, int timeoutSeconds)
        {
            using var client = new AdminGrpcClient("localhost", adminPort);
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                var status = await client.GetStatusAsync();
                if (status != null)
                {
                    return true;
                }
                await Task.Delay(1000);
            }
            return false;
        }
    }
}
