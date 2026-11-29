using System.Linq;
using FluentAssertions;
using RanScheduler.Core.Log;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 日志缓冲区必须能一眼区分系统日志与任务日志：System 带 [System]，Job 带 [Job]。
    /// </summary>
    [Collection("StaticStateTests")]
    public class LoggerMarkerTests
    {
        private static long LastSequence() =>
            LoggerManager.GetRecentLogs(1000).Select(x => x.Sequence).DefaultIfEmpty(0).Max();

        [Fact]
        public void LogSystemAndLogJob_ShouldAddMissingMarkers()
        {
            var before = LastSequence();

            LoggerManager.LogSystem(LogLevel.Information, "plain system message");
            LoggerManager.LogJob(LogLevel.Information, "plain job message", 42);

            var newLogs = LoggerManager.GetRecentLogs(1000)
                .Where(x => x.Sequence > before)
                .ToList();

            var system = newLogs.Single(x => x.Message.Contains("plain system message"));
            var job = newLogs.Single(x => x.Message.Contains("plain job message"));

            system.LogType.Should().Be("System");
            system.Message.Should().StartWith("[System] plain system message");
            job.LogType.Should().Be("Job");
            job.JobId.Should().Be(42);
            job.Message.Should().StartWith("[Job] plain job message");
        }

        [Fact]
        public void ExistingMarkers_ShouldNotBeDuplicated()
        {
            var before = LastSequence();

            LoggerManager.LogSystem(LogLevel.Information, "[System] already marked");
            LoggerManager.LogJob(LogLevel.Information, "[Job] already marked", 43);

            var newLogs = LoggerManager.GetRecentLogs(1000)
                .Where(x => x.Sequence > before)
                .ToList();

            newLogs.Single(x => x.Message.Contains("already marked") && x.LogType == "System")
                .Message.Should().Be("[System] already marked");
            newLogs.Single(x => x.Message.Contains("already marked") && x.LogType == "Job")
                .Message.Should().Be("[Job] already marked");
        }
    }
}
