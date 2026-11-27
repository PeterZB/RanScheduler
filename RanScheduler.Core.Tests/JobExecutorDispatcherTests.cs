using FluentAssertions;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.RanTask;
using RanScheduler.Job;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// JobRetry 必须真正驱动重试：0 表示只执行一次，N 表示失败后再试 N 次。
    /// </summary>
    [Collection("StaticStateTests")]
    public class JobExecutorDispatcherTests : IDisposable
    {
        private readonly TaskSupervisor _supervisor;

        public JobExecutorDispatcherTests()
        {
            EngineContext.JobData.Clear();
            SchedulerEngine.Config = new AppConfig { Mode = (int)EngineRunMode.Memory };

            _supervisor = new TaskSupervisor(new SupervisionPolicy
            {
                EnableDeadlockDetection = false,
                EnableResourceThrottling = false,
                DefaultTimeout = TimeSpan.FromSeconds(5),
                DefaultRetryPolicy = new RetryPolicy
                {
                    MaxRetryCount = 0,
                    RetryInterval = TimeSpan.FromMilliseconds(10)
                }
            });
        }

        public void Dispose()
        {
            _supervisor.Dispose();
        }

        private static TimeJob RegisterJob(long jobId, int jobRetry, Func<IJobExecuteContext, JobExecuteResult> body)
        {
            var job = new TimeJob(jobId, $"Job{jobId}", "* * * * * ?", body, jobRetry);
            EngineContext.AddJob(job);
            return job;
        }

        [Fact]
        public async Task ExecuteAsync_WhenJobRetryIsZero_ShouldAttemptOnce()
        {
            var attempts = 0;
            RegisterJob(9_001, 0, _ =>
            {
                Interlocked.Increment(ref attempts);
                return new JobExecuteResult { IsSuccess = false, ExecuteLog = "always fails" };
            });

            var result = await new JobExecutorDispatcher().ExecuteAsync(9_001, _supervisor, null, null, "test-node");

            result.IsSuccess.Should().BeFalse();
            attempts.Should().Be(1);
        }

        [Fact]
        public async Task ExecuteAsync_ShouldRetryUntilSuccess()
        {
            var attempts = 0;
            RegisterJob(9_002, 2, _ =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                return new JobExecuteResult { IsSuccess = attempt >= 3, ExecuteLog = $"attempt {attempt}" };
            });

            var result = await new JobExecutorDispatcher().ExecuteAsync(9_002, _supervisor, null, null, "test-node");

            result.IsSuccess.Should().BeTrue();
            attempts.Should().Be(3);
        }

        [Fact]
        public async Task ExecuteAsync_ShouldStopAfterJobRetryAttempts()
        {
            var attempts = 0;
            RegisterJob(9_003, 2, _ =>
            {
                Interlocked.Increment(ref attempts);
                return new JobExecuteResult { IsSuccess = false, ExecuteLog = "always fails" };
            });

            var result = await new JobExecutorDispatcher().ExecuteAsync(9_003, _supervisor, null, null, "test-node");

            result.IsSuccess.Should().BeFalse();
            // 1 次首发 + 2 次重试
            attempts.Should().Be(3);
        }

        [Fact]
        public async Task ExecuteAsync_ShouldTreatThrownExceptionAsFailedAttempt()
        {
            var attempts = 0;
            RegisterJob(9_004, 1, _ =>
            {
                var attempt = Interlocked.Increment(ref attempts);
                if (attempt == 1)
                {
                    throw new InvalidOperationException("body blew up");
                }
                return new JobExecuteResult { IsSuccess = true, ExecuteLog = "recovered" };
            });

            var result = await new JobExecutorDispatcher().ExecuteAsync(9_004, _supervisor, null, null, "test-node");

            result.IsSuccess.Should().BeTrue();
            attempts.Should().Be(2);
        }
    }
}
