using FluentAssertions;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Util;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 调度循环的行为约定：一个 occurrence 只触发一次、misfire 跳过并留痕、停机后不再触发。
    /// </summary>
    [Collection("StaticStateTests")]
    public class AbstractEngineSchedulingTests : IAsyncLifetime
    {
        private readonly List<AbstractEngine> _engines = new List<AbstractEngine>();

        public AbstractEngineSchedulingTests()
        {
            EngineContext.JobData.Clear();
            SchedulerEngine.Config = new AppConfig { Mode = (int)EngineRunMode.Memory };
        }

        public Task InitializeAsync()
        {
            return Task.CompletedTask;
        }

        public async Task DisposeAsync()
        {
            foreach (var engine in _engines)
            {
                await engine.StopAsync();
            }
            _engines.Clear();
            EngineContext.JobData.Clear();
        }

        private AbstractEngine CreateEngine()
        {
            var engine = new AbstractEngine
            {
                RunMode = EngineRunMode.Memory,
                BusyScanInterval = TimeSpan.FromMilliseconds(100),
                IdleScanInterval = TimeSpan.FromMilliseconds(100),
                ScanLookahead = TimeSpan.FromSeconds(1),
            };
            _engines.Add(engine);
            return engine;
        }

        /// <summary>
        /// 注册一个"已到期"的任务：cron 的下一次触发在明年 1 月 1 日，因此一个 occurrence 只会触发一次。
        /// </summary>
        private static TimeJob RegisterDueJob(long jobId, Func<IJobExecuteContext, JobExecuteResult> body, long? dueAt = null)
        {
            var job = new TimeJob(jobId, $"Job{jobId}", "0 0 12 1 1 ?", body);
            job.NextTriggerTime = dueAt ?? DateTimeOffset.UtcNow.GetMiliSeconds();
            EngineContext.AddJob(job);
            return job;
        }

        /// <summary>
        /// 注册一个每秒触发的任务，用于验证停机后不再继续触发。
        /// </summary>
        private static TimeJob RegisterRepeatingJob(long jobId, Func<IJobExecuteContext, JobExecuteResult> body)
        {
            var job = new TimeJob(jobId, $"Job{jobId}", "* * * * * ?", body);
            job.NextTriggerTime = DateTimeOffset.UtcNow.GetMiliSeconds();
            EngineContext.AddJob(job);
            return job;
        }

        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!condition() && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }
        }

        [Fact]
        public async Task DueJob_ShouldTriggerExactlyOncePerOccurrence()
        {
            var executed = 0;
            RegisterDueJob(8_001, _ =>
            {
                Interlocked.Increment(ref executed);
                return new JobExecuteResult { IsSuccess = true };
            });

            var engine = CreateEngine();
            engine.Start();
            await Task.Delay(1500);
            await engine.StopAsync();

            executed.Should().Be(1);
        }

        [Fact]
        public async Task MisfiredJob_ShouldBeSkippedAndAdvanced()
        {
            var executed = 0;
            var job = RegisterDueJob(8_002, _ =>
            {
                Interlocked.Increment(ref executed);
                return new JobExecuteResult { IsSuccess = true };
            }, DateTimeOffset.UtcNow.AddMinutes(-5).GetMiliSeconds());

            var engine = CreateEngine();
            engine.Start();
            await Task.Delay(1000);
            await engine.StopAsync();

            executed.Should().Be(0);
            job.NextTriggerTime.Should().BeGreaterThan(DateTimeOffset.UtcNow.GetMiliSeconds());
        }

        [Fact]
        public async Task StopAsync_ShouldStopFurtherTriggers()
        {
            var executed = 0;
            RegisterRepeatingJob(8_003, _ =>
            {
                Interlocked.Increment(ref executed);
                return new JobExecuteResult { IsSuccess = true };
            });

            var engine = CreateEngine();
            engine.Start();

            await WaitUntilAsync(() => Volatile.Read(ref executed) >= 1, TimeSpan.FromSeconds(5));
            await engine.StopAsync();
            var executedAtStop = Volatile.Read(ref executed);

            await Task.Delay(1500);

            executedAtStop.Should().BeGreaterThan(0);
            Volatile.Read(ref executed).Should().Be(executedAtStop);
        }
    }
}
