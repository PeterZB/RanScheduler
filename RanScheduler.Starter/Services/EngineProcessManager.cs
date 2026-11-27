using RanScheduler.Core.Config;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace RanScheduler.Starter.Services
{
    public static class EngineProcessManager
    {
        private static string GetLogDirectory()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "logs");
            if (!Directory.Exists(dir))
            {
                try { Directory.CreateDirectory(dir); } catch { }
            }
            return dir;
        }

        public static string GetPidFilePath(string modeLabel)
        {
            return Path.Combine(GetLogDirectory(), $"{modeLabel}.pid");
        }

        public static int? GetAdminPort(string configPath)
        {
            try
            {
                var config = ConfigurationLoader.LoadConfiguration(configPath);
                var nodeAddress = config.Cluster?.NodeAddress ?? "localhost:5001";
                var parts = nodeAddress.Split(':');
                if (parts.Length == 2 && int.TryParse(parts[1], out int port))
                {
                    return port + 1000;
                }
            }
            catch { }
            return null;
        }

        public static Process? Start(string configPath, string modeLabel)
        {
            string appDirectory = AppContext.BaseDirectory;
            string? solutionRoot = FindSolutionRoot(appDirectory);
            if (solutionRoot == null)
            {
                Console.WriteLine($"❌ 无法定位解决方案根目录。请确保 {modeLabel}.yaml 配置文件存在。");
                return null;
            }

            string currentTfm = $"net{Environment.Version.Major}.{Environment.Version.Minor}";
            string consoleProjectDir = Path.Combine(solutionRoot, "RanScheduler.Console");
            string consoleProjectFile = Path.Combine(consoleProjectDir, "RanScheduler.Test.csproj");

            // 1. Prefer published standalone executable (release)
            string publishedExe = Path.Combine(consoleProjectDir, "bin", "Release", currentTfm, "win-x64", "publish", "RanScheduler.Test.exe");
            // 2. Fallback to debug built dll
            string dllPath = Path.Combine(consoleProjectDir, "bin", "Debug", currentTfm, "RanScheduler.Test.dll");

            ProcessStartInfo psi;
            if (File.Exists(publishedExe))
            {
                psi = new ProcessStartInfo(publishedExe, $"--config \"{configPath}\"")
                {
                    WorkingDirectory = solutionRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };
            }
            else if (File.Exists(dllPath))
            {
                psi = new ProcessStartInfo("dotnet", $"\"{dllPath}\" --config \"{configPath}\"")
                {
                    WorkingDirectory = solutionRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };
            }
            else
            {
                psi = new ProcessStartInfo("dotnet", $"run --project \"{consoleProjectFile}\" --framework {currentTfm} -- --config \"{configPath}\"")
                {
                    WorkingDirectory = solutionRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };
            }

            var process = Process.Start(psi);
            if (process == null) return null;

            try
            {
                // 连同进程身份一起落盘：仅凭 PID 无法区分"引擎"和"复用了该 PID 的无关进程"
                File.WriteAllText(
                    GetPidFilePath(modeLabel),
                    $"pid={process.Id};start={process.StartTime.ToUniversalTime():O};name={process.ProcessName}");
            }
            catch { }

            return process;
        }

        private static string? FindSolutionRoot(string startDirectory)
        {
            string current = startDirectory;
            for (int i = 0; i < 10; i++)
            {
                if (Directory.Exists(Path.Combine(current, "config")) &&
                    Directory.Exists(Path.Combine(current, "RanScheduler.Console")) &&
                    File.Exists(Path.Combine(current, "RanScheduler.Console", "RanScheduler.Test.csproj")))
                {
                    return current;
                }

                // Also accept directory containing solution file
                if (Directory.GetFiles(current, "*.sln").Length > 0 &&
                    Directory.Exists(Path.Combine(current, "config")))
                {
                    return current;
                }

                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent;
            }
            return null;
        }

        /// <summary>
        /// PID 文件内容：`pid=..;start=..;name=..`。
        /// </summary>
        /// <param name="Pid">进程 ID</param>
        /// <param name="StartTimeUtc">进程启动时间（UTC）；<see cref="DateTime.MinValue"/> 表示旧格式、身份未知</param>
        /// <param name="ProcessName">进程名；空表示旧格式、身份未知</param>
        private sealed record PidRecord(int Pid, DateTime StartTimeUtc, string ProcessName);

        public static (bool running, int pid) IsRunning(string modeLabel)
        {
            var record = ReadPidRecord(modeLabel);
            if (record == null) return (false, 0);

            try
            {
                var proc = Process.GetProcessById(record.Pid);
                if (proc.HasExited || !MatchesRecord(proc, record))
                {
                    // 进程不在了，或 PID 已被别的进程复用
                    DeletePidFile(modeLabel);
                    return (false, 0);
                }
                return (true, record.Pid);
            }
            catch
            {
                DeletePidFile(modeLabel);
                return (false, 0);
            }
        }

        private static PidRecord? ReadPidRecord(string modeLabel)
        {
            string pidFile = GetPidFilePath(modeLabel);
            if (!File.Exists(pidFile)) return null;

            try
            {
                var text = File.ReadAllText(pidFile).Trim();
                if (int.TryParse(text, out int legacyPid))
                {
                    // 旧格式只有 PID：按进程名做弱校验
                    return new PidRecord(legacyPid, DateTime.MinValue, string.Empty);
                }

                var fields = text.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => part.Split('=', 2))
                    .Where(pair => pair.Length == 2)
                    .ToDictionary(pair => pair[0], pair => pair[1]);

                if (!fields.TryGetValue("pid", out var pidText) || !int.TryParse(pidText, out int pid))
                {
                    return null;
                }

                if (!fields.TryGetValue("start", out var startText) ||
                    !DateTime.TryParse(startText, null, System.Globalization.DateTimeStyles.RoundtripKind, out var startTime))
                {
                    return null;
                }

                fields.TryGetValue("name", out var processName);
                return new PidRecord(pid, startTime.ToUniversalTime(), processName ?? string.Empty);
            }
            catch
            {
                return null;
            }
        }

        private static bool MatchesRecord(Process proc, PidRecord record)
        {
            try
            {
                if (record.StartTimeUtc == DateTime.MinValue)
                {
                    // 身份未知：只接受像引擎的进程，避免对无关进程做进程树 Kill
                    return proc.ProcessName.Contains("dotnet", StringComparison.OrdinalIgnoreCase)
                        || proc.ProcessName.Contains("RanScheduler", StringComparison.OrdinalIgnoreCase);
                }

                if (!string.IsNullOrEmpty(record.ProcessName) &&
                    !string.Equals(proc.ProcessName, record.ProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                // PID 复用后启动时间必然不同；容差 2 秒抵消时间格式化误差
                return Math.Abs((proc.StartTime.ToUniversalTime() - record.StartTimeUtc).TotalSeconds) < 2;
            }
            catch
            {
                // 读不到进程信息（权限或已退出）：无法确认身份，按不匹配处理
                return false;
            }
        }

        public static async Task<bool> StopAsync(string modeLabel, int? adminPort)
        {
            var (running, pid) = IsRunning(modeLabel);
            if (!running) return false;

            // Try gRPC graceful stop first
            if (adminPort.HasValue)
            {
                try
                {
                    using var client = new AdminGrpcClient("localhost", adminPort.Value);
                    if (await client.StopEngineAsync(false))
                    {
                        await Task.Delay(2000);
                        if (!IsRunning(modeLabel).running)
                        {
                            DeletePidFile(modeLabel);
                            return true;
                        }
                    }
                }
                catch { }
            }

            // Fallback to process kill
            try
            {
                var proc = Process.GetProcessById(pid);
                proc.Kill(entireProcessTree: true);
                await Task.Delay(1000);
                DeletePidFile(modeLabel);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void DeletePidFile(string modeLabel)
        {
            try
            {
                File.Delete(GetPidFilePath(modeLabel));
            }
            catch { }
        }
    }
}
