using FluentAssertions;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Tests.TestHelpers;
using RanScheduler.Job;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests
{
    [Collection("StaticStateTests")]
    public class EngineContextTests
    {
        public EngineContextTests()
        {
            // 每个测试前清理静态状态
            EngineContext.JobData.Clear();
        }

        [Fact]
        public void AddJob_ShouldStoreJobInDictionary()
        {
            // Arrange
            var job = new MockJob { JobId = 1, JobName = "TestJob" };

            // Act
            var result = EngineContext.AddJob(job);

            // Assert
            result.Should().BeTrue();
            EngineContext.JobData.Should().ContainKey("1");
            EngineContext.JobData["1"].JobName.Should().Be("TestJob");
        }

        [Fact]
        public void AddJob_WhenLimitReached_ShouldReturnFalse()
        {
            // Arrange - 添加 100 个 Job 达到上限
            for (int i = 1; i <= 100; i++)
            {
                EngineContext.AddJob(new MockJob { JobId = i });
            }

            // Act
            var result = EngineContext.AddJob(new MockJob { JobId = 101 });

            // Assert
            result.Should().BeFalse();
            EngineContext.JobData.Should().HaveCount(100);
        }

        [Fact]
        public void RemoveJob_ByJobObject_ShouldRemoveFromDictionary()
        {
            // Arrange
            var job = new MockJob { JobId = 1 };
            EngineContext.AddJob(job);

            // Act
            var result = EngineContext.RemoveJob(job);

            // Assert
            result.Should().BeTrue();
            EngineContext.JobData.Should().NotContainKey("1");
        }

        [Fact]
        public void RemoveJob_ByJobId_ShouldRemoveFromDictionary()
        {
            // Arrange
            EngineContext.AddJob(new MockJob { JobId = 2 });

            // Act
            var result = EngineContext.RemoveJob(2);

            // Assert
            result.Should().BeTrue();
            EngineContext.JobData.Should().NotContainKey("2");
        }

        [Fact]
        public void UpdateJob_ShouldUpdateExistingJob()
        {
            // Arrange
            var original = new MockJob { JobId = 1, JobName = "Original" };
            EngineContext.AddJob(original);

            var updated = new MockJob { JobId = 1, JobName = "Updated" };

            // Act
            var result = EngineContext.UpdateJob(updated);

            // Assert
            result.Should().BeTrue();
            EngineContext.JobData["1"].JobName.Should().Be("Updated");
        }

        [Fact]
        public void JobData_ShouldBeThreadSafe_ConcurrentAdd()
        {
            // Arrange
            var tasks = new List<Task>();

            // Act - 100 个线程并发添加
            for (int i = 1; i <= 100; i++)
            {
                var jobId = i;
                tasks.Add(Task.Run(() =>
                {
                    EngineContext.AddJob(new MockJob { JobId = jobId });
                }));
            }

            Task.WaitAll(tasks.ToArray());

            // Assert
            EngineContext.JobData.Should().HaveCount(100);
        }
    }
}
