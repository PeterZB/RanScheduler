using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using FluentAssertions;
using RanScheduler.Core.Job;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// Python 进程模式端到端：request/result 文件、stdout 日志、结果解析。
    /// </summary>
    [Collection("StaticStateTests")]
    public class ExternalJobExecutorTests
    {
        [Fact]
        public async Task PythonJob_ShouldReturnResultAndCaptureStdout()
        {
            if (!HasPython())
            {
                return;
            }

            var dir = Path.Combine(Path.GetTempPath(), "ranscheduler-py-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var script = Path.Combine(dir, "job.py");
            await File.WriteAllTextAsync(script, """
import argparse, json
parser = argparse.ArgumentParser()
parser.add_argument('--request', required=True)
parser.add_argument('--result', required=True)
args = parser.parse_args()
request = json.load(open(args.request, encoding='utf-8'))
print(f"[PythonJob] args={request['arguments']}")
json.dump({
    'success': True,
    'log': 'python result',
    'result': {'language': 'python', 'value': 42},
    'error': None
}, open(args.result, 'w', encoding='utf-8'))
""");

            try
            {
                var job = new TimeJob(
                    9001,
                    "py-test",
                    "0/30 * * * * ?",
                    null,
                    0)
                {
                    JobSourceType = JobType.PythonScript,
                    JobAddress = script,
                    JobData = "{\"hello\":\"world\"}",
                };

                var result = await ExternalJobExecutor.ExecuteAsync(job, CancellationToken.None);

                result.IsSuccess.Should().BeTrue(result.ExecuteLog);
                result.ExecuteLog.Should().Be("python result");
                result.ExecuteResult.Should().NotBeNull();
                var json = JsonSerializer.Serialize(result.ExecuteResult);
                json.Should().Contain("python").And.Contain("42");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static bool HasPython()
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "python",
                    ArgumentList = { "--version" },
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                });
                process!.WaitForExit(5000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
