using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using RanScheduler.Core.Job;
using RanScheduler.Core.Log;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// DLL 调用边界必须把插件里的 Console 输出写进 Job 日志缓冲（rs logs 的来源）。
    /// </summary>
    [Collection("StaticStateTests")]
    public class DllJobOutputIntegrationTests
    {
        [Fact]
        public void AssemblyJobExecutor_ShouldForwardPluginConsoleOutputToJobLog()
        {
            var dllPath = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..",
                "RanScheduler.TestJobs", "bin", "Release", "net8.0", "RanScheduler.TestJobs.dll"));

            if (!File.Exists(dllPath))
            {
                return;
            }

            var before = LoggerManager.GetRecentLogs(1000)
                .Select(x => x.Sequence)
                .DefaultIfEmpty(0)
                .Max();

            var context = new BaseJobExecuteContext(
                jobId: 9001,
                jobName: "parameterized-test",
                Retry: 0,
                jobCron: "0/30 * * * * ?");

            var result = AssemblyJobExecutor.ExecuteMethodWithCache(
                dllPath,
                "RanScheduler.TestJobs.Jobs.ParameterizedJob::ExecuteJob",
                context);

            result.IsSuccess.Should().BeTrue();

            var captured = LoggerManager.GetRecentLogs(1000)
                .Where(x => x.Sequence > before && x.Message.StartsWith("[JobOutput]"))
                .Select(x => x.Message)
                .ToList();

            captured.Should().Contain(message => message.Contains("Starting with parameters"));
            captured.Should().Contain(message => message.Contains("Scanning"));
        }
    }
}
