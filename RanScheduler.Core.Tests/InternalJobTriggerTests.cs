using FluentAssertions;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.Trigger;
using RanScheduler.Core.Tests.TestHelpers;
using RanScheduler.Core.RanTask;
using RanScheduler.Job;
using System;
using Xunit;

namespace RanScheduler.Core.Tests
{
    [Collection("StaticStateTests")]
    public class InternalJobTriggerTests : IDisposable
    {
        private readonly TaskSupervisor _supervisor;

        public InternalJobTriggerTests()
        {
            // 清理静态状态
            EngineContext.JobData.Clear();
            DistributedContext.NodeId = string.Empty;
            DistributedContext.LeaderNodeId = string.Empty;
            
            // 确保 SchedulerEngine.Config 不为 null
            if (SchedulerEngine.Config == null)
            {
                SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
                { 
                    Mode = (int)EngineRunMode.SingleDb,
                    Cluster = new RanScheduler.Core.Config.ClusterConfig()
                };

            }

            // 提供轻量级的 TaskSupervisor，禁用重试和后台检测以减少测试耗时
            _supervisor = new TaskSupervisor(new SupervisionPolicy
            {
                DefaultRetryPolicy = new RetryPolicy { MaxRetryCount = 0 },
                EnableDeadlockDetection = false,
                EnableResourceThrottling = false,
                DefaultTimeout = TimeSpan.FromSeconds(1)
            });
        }

        public void Dispose()
        {
            _supervisor?.Dispose();
        }

        [Fact]
        public void Trigger_MemoryJob_ShouldExecuteFunc()
        {
            // Arrange
            var executed = false;
            var job = new MockJob
            {
                JobId = 1,
                JobName = "MemoryJob",
                JobSourceType = JobType.Memory,
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            // 设置 Single 模式避免分布式分支
            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb 
            };

            // Act
            // 注意：Trigger 是 async void，无法直接等待
            // 使用 Task.Delay 等待异步操作完成
            InternalJobTrigger.Trigger(1, _supervisor);
            System.Threading.Thread.Sleep(100);

            // Assert
            executed.Should().BeTrue();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
        }

        [Fact]
        public void Trigger_MemoryJob_WithNullFunc_ShouldNotCrash()
        {
            // Arrange
            var job = new MockJob
            {
                JobId = 2,
                JobName = "NullFuncJob",
                JobSourceType = JobType.Memory,
                Func = null!
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb 
            };

            // Act
            var act = () =>
            {
                InternalJobTrigger.Trigger(2, _supervisor);
                System.Threading.Thread.Sleep(100);
            };

            // Assert - 不应抛出异常
            act.Should().NotThrow();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
        }

        [Fact]
        public void Trigger_NonExistentJob_ShouldNotThrow()
        {
            // Arrange
            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.Memory 
            };

            // Act
            var act = () =>
            {
                InternalJobTrigger.Trigger(9999, _supervisor);
                System.Threading.Thread.Sleep(100);
            };

            // Assert
            act.Should().NotThrow();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
        }

        [Fact]
        public void Trigger_DistributedMode_NonLeader_ShouldReturnSilently()
        {
            // Arrange
            var job = new MockJob
            {
                JobId = 3,
                JobName = "DllJob",
                JobSourceType = JobType.Dll,
                Func = (ctx) =>
                {
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);  // 也添加到 EngineContext 确保能查到

            // 设置分布式模式，非 Leader
            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.Distributed 
            };
            DistributedContext.NodeId = "worker-1";
            DistributedContext.LeaderNodeId = "leader-1";

            var executed = false;
            job.Func = (ctx) =>
            {
                executed = true;
                return new JobExecuteResult { IsSuccess = true };
            };

            // Act
            InternalJobTrigger.Trigger(3, _supervisor);
            System.Threading.Thread.Sleep(100);

            // Assert - Dll Job 在分布式模式下不应在 Worker 上执行
            executed.Should().BeFalse();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
            DistributedContext.NodeId = string.Empty;
            DistributedContext.LeaderNodeId = string.Empty;
        }

        [Fact]
        public void Trigger_MemoryJob_HasHigherPriorityThanDistributedCheck()
        {
            // Arrange - Memory Job 即使在分布式模式下也应直接执行
            var executed = false;
            var job = new MockJob
            {
                JobId = 4,
                JobName = "MemoryJobDistributed",
                JobSourceType = JobType.Memory,
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.Distributed 
            };
            DistributedContext.NodeId = "worker-1";
            DistributedContext.LeaderNodeId = "leader-1";

            // Act
            InternalJobTrigger.Trigger(4, _supervisor).GetAwaiter().GetResult();

            // Assert - Memory Job 应该直接执行，不受分布式模式影响
            executed.Should().BeTrue();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
            DistributedContext.NodeId = string.Empty;
            DistributedContext.LeaderNodeId = string.Empty;
        }

        [Fact]
        public void Trigger_SuspendedJob_ShouldNotExecute()
        {
            // Arrange
            var executed = false;
            var job = new MockJob
            {
                JobId = 5,
                JobName = "SuspendedJob",
                JobSourceType = JobType.Memory,
                JobStatus = 1,  // 暂停
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb 
            };

            // Act
            InternalJobTrigger.Trigger(5, _supervisor);
            System.Threading.Thread.Sleep(100);

            // Assert
            executed.Should().BeFalse();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
        }

        [Fact]
        public void Trigger_DisabledJob_ShouldNotExecute()
        {
            // Arrange
            var executed = false;
            var job = new MockJob
            {
                JobId = 6,
                JobName = "DisabledJob",
                JobSourceType = JobType.Memory,
                JobStatus = 2,  // 弃用
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb 
            };

            // Act
            InternalJobTrigger.Trigger(6, _supervisor);
            System.Threading.Thread.Sleep(100);

            // Assert
            executed.Should().BeFalse();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
        }

        [Fact]
        public void Trigger_OneTimeJob_AfterExecution_ShouldNotExecuteAgain()
        {
            // Arrange
            var executed = false;
            var job = new MockJob
            {
                JobId = 7,
                JobName = "OneTimeJob",
                JobSourceType = JobType.Memory,
                JobStatus = 3,  // 已执行过一次
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb 
            };

            // Act
            InternalJobTrigger.Trigger(7, _supervisor);
            System.Threading.Thread.Sleep(100);

            // Assert
            executed.Should().BeFalse();

            // 恢复配置
            SchedulerEngine.Config.Mode = originalMode;
        }
        [Fact]
        public void Trigger_PausedJob_ShouldNotExecute()
        {
            var executed = false;
            var job = new MockJob
            {
                JobId = 8,
                JobName = "PausedJob",
                JobSourceType = JobType.Memory,
                JobStatus = 1,
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb,
                Cluster = new RanScheduler.Core.Config.ClusterConfig()
            };

            InternalJobTrigger.Trigger(8, _supervisor);
            System.Threading.Thread.Sleep(100);

            executed.Should().BeFalse();

            SchedulerEngine.Config.Mode = originalMode;
        }

        [Fact]
        public void Trigger_DeprecatedJob_ShouldNotExecute()
        {
            var executed = false;
            var job = new MockJob
            {
                JobId = 9,
                JobName = "DeprecatedJob",
                JobSourceType = JobType.Memory,
                JobStatus = 2,
                Func = (ctx) =>
                {
                    executed = true;
                    return new JobExecuteResult { IsSuccess = true };
                }
            };
            EngineContext.AddJob(job);

            var originalMode = SchedulerEngine.Config.Mode;
            SchedulerEngine.Config = new RanScheduler.Core.Config.AppConfig 
            { 
                Mode = (int)EngineRunMode.SingleDb,
                Cluster = new RanScheduler.Core.Config.ClusterConfig()
            };

            InternalJobTrigger.Trigger(9, _supervisor);
            System.Threading.Thread.Sleep(100);

            executed.Should().BeFalse();

            SchedulerEngine.Config.Mode = originalMode;
        }
    }
}
