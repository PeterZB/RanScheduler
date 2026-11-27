using FluentAssertions;
using RanScheduler.Core.Config;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Util;
using System;
using System.Threading.Tasks;
using Xunit;
using EngineRunMode = RanScheduler.Core.Engine.EngineRunMode;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 引擎与配置的接线约定：job 段的每个字段都要真的作用到监管策略上，创建任务要校验 cron。
    /// </summary>
    [Collection("StaticStateTests")]
    public class AbstractEngineConfigurationTests
    {
        private static AppConfig ConfigWith(AppJobConfig job)
        {
            return new AppConfig { Mode = (int)EngineRunMode.Memory, Job = job };
        }

        [Fact]
        public void TaskSupervisor_ShouldTakeItsPolicyFromTheJobSection()
        {
            SchedulerEngine.Config = ConfigWith(new AppJobConfig
            {
                MaxConcurrency = 7,
                TimeOut = 90,
                DeadLockDetection = 45,
                Retry = new AppJobRetryConfig { Retries = 4, Delay = 6, ExponentialBackoff = true },
            });

            var policy = new AbstractEngine().TaskSupervisor.GetPolicy();

            policy.MaxConcurrency.Should().Be(7);
            policy.DefaultTimeout.Should().Be(TimeSpan.FromSeconds(90));
            policy.EnableDeadlockDetection.Should().BeTrue();
            policy.DeadlockThreshold.Should().Be(TimeSpan.FromSeconds(45));
            policy.DefaultRetryPolicy.MaxRetryCount.Should().Be(4);
            policy.DefaultRetryPolicy.RetryInterval.Should().Be(TimeSpan.FromSeconds(6));
            policy.DefaultRetryPolicy.UseExponentialBackoff.Should().BeTrue();
        }

        [Fact]
        public void TaskSupervisor_ShouldDisableDeadlockDetectionWhenThresholdIsZero()
        {
            SchedulerEngine.Config = ConfigWith(new AppJobConfig { DeadLockDetection = 0 });

            new AbstractEngine().TaskSupervisor.GetPolicy().EnableDeadlockDetection.Should().BeFalse();
        }

        [Fact]
        public void TaskSupervisor_ShouldBeBuiltFromTheConfigInEffectAtFirstAccess()
        {
            SchedulerEngine.Config = ConfigWith(new AppJobConfig { MaxConcurrency = 3 });
            var engine = new AbstractEngine();

            // 派生类的构造函数在 base 之后才给 Config 赋值，因此策略必须在首次访问时按当时的配置构建
            SchedulerEngine.Config = ConfigWith(new AppJobConfig { MaxConcurrency = 11 });

            engine.TaskSupervisor.GetPolicy().MaxConcurrency.Should().Be(11);
        }

        [Fact]
        public void TaskSupervisor_ShouldSurviveConfigValuesThatWouldBreakTheSupervisor()
        {
            // 信号量容量为 0 会让每个任务永久等待：非法取值必须回落到可用值
            SchedulerEngine.Config = ConfigWith(new AppJobConfig
            {
                MaxConcurrency = 0,
                TimeOut = 0,
                Retry = new AppJobRetryConfig { Delay = 0 },
            });

            var policy = new AbstractEngine().TaskSupervisor.GetPolicy();

            policy.MaxConcurrency.Should().BeGreaterThan(0);
            policy.DefaultTimeout.Should().BeGreaterThan(TimeSpan.Zero);
            policy.DefaultRetryPolicy.RetryInterval.Should().BeGreaterThan(TimeSpan.Zero);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("0 0 12 * * *")]
        [InlineData("not a cron")]
        public async Task AddJob_ShouldRejectAnUnparsableCron(string cron)
        {
            SchedulerEngine.Config = ConfigWith(new AppJobConfig());
            var engine = new AbstractEngine();
            var job = new TimeJob { JobId = 7_001, JobName = "Bad", JobCron = cron, JobSourceType = JobType.Memory };

            await Assert.ThrowsAsync<ArgumentException>(() => engine.AddJob(job));
        }

        [Fact]
        public async Task AddJob_ShouldComputeTheFirstTriggerTimeWhenTheCallerDidNot()
        {
            SchedulerEngine.Config = ConfigWith(new AppJobConfig());
            var engine = new AbstractEngine();
            var job = new TimeJob
            {
                JobId = 7_002,
                JobName = "NoTriggerTime",
                JobCron = "0 0 12 1 1 ?",
                JobSourceType = JobType.Memory,
                NextTriggerTime = 0,
            };

            try
            {
                await engine.AddJob(job);

                // NextTriggerTime 为 0 的任务永远不会到期
                job.NextTriggerTime.Should().BeGreaterThan(DateTimeOffset.UtcNow.GetMiliSeconds());
                job.NextReadableTriggerTime.Should().NotBeNullOrEmpty();
            }
            finally
            {
                EngineContext.JobData.Clear();
            }
        }
    }
}
