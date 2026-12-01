using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace RanScheduler.Core.Job
{
    /// <summary>
    /// 节点启动时检测外部语言运行时，结果通过 Admin GetStatus 展示在节点界面。
    /// </summary>
    public sealed record RuntimeInfo(
        string Name,
        bool Available,
        string Version,
        string Executable,
        string Error);

    public static class RuntimeDetector
    {
        private const int TimeoutMs = 3000;

        private static readonly Lazy<IReadOnlyList<RuntimeInfo>> Cached = new(DetectAll);

        public static IReadOnlyList<RuntimeInfo> GetCached() => Cached.Value;

        public static IReadOnlyList<RuntimeInfo> DetectAll()
        {
            var python = Detect("python", "RANSCHEDULER_PYTHON", "python", "--version");
            var java = Detect("java", "RANSCHEDULER_JAVA", "java", "-version");
            var go = Detect("go", "RANSCHEDULER_GO", "go", "version");

            // Go 任务执行的是编译后的二进制，不要求节点安装 Go 工具链。
            // 没有 go 命令时仍把它标为可用，只是版本显示为 binary mode。
            if (!go.Available)
            {
                go = go with
                {
                    Available = true,
                    Version = "binary mode",
                    Error = "Go toolchain not installed; compiled binaries are supported"
                };
            }

            return new[] { python, java, go };
        }

        private static RuntimeInfo Detect(string name, string envName, string fallbackExecutable, string versionArgument)
        {
            var executable = Environment.GetEnvironmentVariable(envName);
            if (string.IsNullOrWhiteSpace(executable))
            {
                executable = fallbackExecutable;
            }
            else
            {
                executable = executable.Trim();
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                startInfo.ArgumentList.Add(versionArgument);

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return new RuntimeInfo(name, false, string.Empty, executable, "could not start process");
                }

                var stdout = process.StandardOutput.ReadToEnd();
                var stderr = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(TimeoutMs))
                {
                    try { process.Kill(true); } catch { }
                    return new RuntimeInfo(name, false, string.Empty, executable, "version check timed out");
                }

                var output = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
                var firstLine = output
                    .Replace("\r\n", "\n")
                    .Replace('\r', '\n')
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault()?
                    .Trim() ?? string.Empty;

                if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(firstLine))
                {
                    return new RuntimeInfo(name, false, string.Empty, executable,
                        $"version check exited with code {process.ExitCode}");
                }

                // Java 的 -version 输出到 stderr，Go/Python 是 stdout；统一取首行。
                if (firstLine.Length > 120)
                {
                    firstLine = firstLine[..120];
                }

                return new RuntimeInfo(name, true, firstLine, executable, string.Empty);
            }
            catch (Exception ex)
            {
                return new RuntimeInfo(name, false, string.Empty, executable, ex.Message);
            }
        }
    }
}
