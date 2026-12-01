using System.Diagnostics;
using System.Text;
using System.Text.Json;
using RanScheduler.Core.Config;
using RanScheduler.Core.Log;
using RanScheduler.Job;

namespace RanScheduler.Core.Job
{
    /// <summary>
    /// 以“外部进程 + 请求/结果 JSON 文件”的方式执行 Python / Go / Java 任务。
    /// </summary>
    /// <remarks>
    /// 引擎不加载第三方运行时，只负责：
    ///   1. 生成临时 request.json；
    ///   2. 启动用户脚本/二进制/JAR；
    ///   3. 捕获 stdout/stderr 写入 Job 日志；
    ///   4. 读取 result.json 或退出码。
    ///
    /// 进程协议由各语言 SDK/模板实现：
    ///   python  script.py --request request.json --result result.json [--entry func]
    ///   go      job.exe   --request request.json --result result.json
    ///   java    java -jar job.jar --request request.json --result result.json
    ///           （JobFuncName 非空时用 java -cp job.jar MainClass ...）
    /// </remarks>
    public static class ExternalJobExecutor
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static async Task<JobExecuteResult> ExecuteAsync(TimeJob job, CancellationToken ct)
        {
            var requestFile = Path.Combine(Path.GetTempPath(), $"ranscheduler-{job.JobId}-{Guid.NewGuid():N}.request.json");
            var resultFile = Path.Combine(Path.GetTempPath(), $"ranscheduler-{job.JobId}-{Guid.NewGuid():N}.result.json");

            try
            {
                var artifactPath = ResolveArtifactPath(job.JobAddress);
                if (!File.Exists(artifactPath))
                {
                    return Failure($"External job artifact not found: {artifactPath}");
                }

                var startInfo = BuildStartInfo(job, artifactPath, requestFile, resultFile);
                var request = BuildRequest(job);
                await File.WriteAllTextAsync(requestFile, JsonSerializer.Serialize(request, JsonOptions), Utf8NoBom, ct);

                using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                if (!process.Start())
                {
                    return Failure($"Failed to start external runtime for job {job.JobId}.");
                }

                var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
                var stderrTask = process.StandardError.ReadToEndAsync(ct);

                try
                {
                    await process.WaitForExitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    TryKill(process);
                    throw;
                }

                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                LogProcessOutput(job.JobId, stdout, stderr);

                var resultText = File.Exists(resultFile) ? await File.ReadAllTextAsync(resultFile, ct) : string.Empty;
                return ParseResult(job.JobId, process.ExitCode, stdout, stderr, resultText);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LoggerManager.LogJob(LogLevel.Error, $"[Job] External job {job.JobId} failed: {ex.Message}", job.JobId, ex);
                return Failure(ex.Message);
            }
            finally
            {
                TryDelete(requestFile);
                TryDelete(resultFile);
            }
        }

        private static ProcessStartInfo BuildStartInfo(TimeJob job, string artifactPath, string requestFile, string resultFile)
        {
            var startInfo = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(artifactPath) ?? AppContext.BaseDirectory,
            };

            switch (job.JobSourceType)
            {
                case JobType.PythonScript:
                    startInfo.FileName = ResolveExecutable("RANSCHEDULER_PYTHON", "python");
                    startInfo.ArgumentList.Add("-u");
                    startInfo.ArgumentList.Add(artifactPath);
                    startInfo.ArgumentList.Add("--request");
                    startInfo.ArgumentList.Add(requestFile);
                    startInfo.ArgumentList.Add("--result");
                    startInfo.ArgumentList.Add(resultFile);
                    if (!string.IsNullOrWhiteSpace(job.JobFuncName))
                    {
                        startInfo.ArgumentList.Add("--entry");
                        startInfo.ArgumentList.Add(job.JobFuncName.Trim());
                    }
                    break;

                case JobType.Go:
                    startInfo.FileName = artifactPath;
                    startInfo.ArgumentList.Add("--request");
                    startInfo.ArgumentList.Add(requestFile);
                    startInfo.ArgumentList.Add("--result");
                    startInfo.ArgumentList.Add(resultFile);
                    break;

                case JobType.Java:
                    startInfo.FileName = ResolveExecutable("RANSCHEDULER_JAVA", "java");
                    if (!string.IsNullOrWhiteSpace(job.JobFuncName))
                    {
                        startInfo.ArgumentList.Add("-cp");
                        startInfo.ArgumentList.Add(artifactPath);
                        startInfo.ArgumentList.Add(job.JobFuncName.Trim());
                    }
                    else
                    {
                        startInfo.ArgumentList.Add("-jar");
                        startInfo.ArgumentList.Add(artifactPath);
                    }
                    startInfo.ArgumentList.Add("--request");
                    startInfo.ArgumentList.Add(requestFile);
                    startInfo.ArgumentList.Add("--result");
                    startInfo.ArgumentList.Add(resultFile);
                    break;

                default:
                    throw new InvalidOperationException($"Unsupported external job type: {job.JobSourceType}");
            }

            // 给任务一个稳定的环境变量入口；用户代码也可以只读 request.json。
            startInfo.Environment["RANSCHEDULER_JOB_ID"] = job.JobId.ToString();
            startInfo.Environment["RANSCHEDULER_JOB_NAME"] = job.JobName;
            return startInfo;
        }

        private static object BuildRequest(TimeJob job)
        {
            object arguments;
            if (!string.IsNullOrWhiteSpace(job.JobData))
            {
                try
                {
                    using var doc = JsonDocument.Parse(job.JobData);
                    arguments = doc.RootElement.Clone();
                }
                catch
                {
                    arguments = job.JobData;
                }
            }
            else
            {
                arguments = new { };
            }

            return new
            {
                jobId = job.JobId,
                jobName = job.JobName,
                jobCron = job.JobCron,
                firingTime = job.LastTriggerTime > 0 ? job.LastTriggerTime : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                timeoutSeconds = job.JobTimeoutSeconds,
                arguments
            };
        }

        private static JobExecuteResult ParseResult(long jobId, int exitCode, string stdout, string stderr, string resultText)
        {
            if (!string.IsNullOrWhiteSpace(resultText))
            {
                try
                {
                    using var doc = JsonDocument.Parse(resultText);
                    var root = doc.RootElement;
                    var success = root.TryGetProperty("success", out var successProperty)
                        ? successProperty.ValueKind == JsonValueKind.True
                        : exitCode == 0;
                    var log = GetString(root, "log");
                    var error = GetString(root, "error");
                    var result = root.TryGetProperty("result", out var resultProperty)
                        ? (object)resultProperty.Clone()
                        : null;

                    return new JobExecuteResult
                    {
                        IsSuccess = success && exitCode == 0,
                        ExecuteLog = !string.IsNullOrWhiteSpace(error)
                            ? error
                            : !string.IsNullOrWhiteSpace(log) ? log : (success ? "External job completed" : "External job failed"),
                        ExecuteResult = result
                    };
                }
                catch (Exception ex)
                {
                    return Failure($"Invalid result JSON from external job: {ex.Message}");
                }
            }

            if (exitCode != 0)
            {
                return Failure($"External job exited with code {exitCode}: {Truncate(stderr)}");
            }

            return new JobExecuteResult
            {
                IsSuccess = true,
                ExecuteLog = Truncate(stdout),
                ExecuteResult = stdout
            };
        }

        private static void LogProcessOutput(long jobId, string stdout, string stderr)
        {
            foreach (var line in SplitLines(stdout))
            {
                LoggerManager.LogJob(LogLevel.Information, $"[JobOutput] {line}", jobId);
            }
            foreach (var line in SplitLines(stderr))
            {
                LoggerManager.LogJob(LogLevel.Warning, $"[JobError] {line}", jobId);
            }
        }

        private static IEnumerable<string> SplitLines(string? text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(line)) yield return line;
            }
        }

        private static string ResolveArtifactPath(string? address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("External job artifact path is empty.");
            }

            var path = address.Trim();
            if (Path.IsPathRooted(path))
            {
                return Path.GetFullPath(path);
            }

            var fromBase = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));
            if (File.Exists(fromBase))
            {
                return fromBase;
            }

            return Path.GetFullPath(path);
        }

        private static string ResolveExecutable(string envName, string fallback)
        {
            var configured = Environment.GetEnvironmentVariable(envName);
            return string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();
        }

        private static string GetString(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString() ?? string.Empty
                : string.Empty;
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // 进程可能已经退出
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static JobExecuteResult Failure(string message) => new()
        {
            IsSuccess = false,
            ExecuteLog = message,
            ExecuteResult = null
        };

        private static string Truncate(string text, int max = 2000) =>
            text.Length <= max ? text.Trim() : text.Substring(0, max).Trim() + "...";
    }
}
