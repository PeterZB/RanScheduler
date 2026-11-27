using FluentAssertions;
using RanScheduler.Core.Engine;
using Xunit;

namespace RanScheduler.Core.Tests
{
    [Collection("StaticStateTests")]
    public class DistributedContextTests
    {
        public DistributedContextTests()
        {
            // 每个测试前清理静态状态
            DistributedContext.NodeId = string.Empty;
            DistributedContext.LeaderNodeId = string.Empty;
        }

        [Fact]
        public void IsLeader_WhenNodeIdEqualsLeaderNodeId_ShouldBeTrue()
        {
            // Arrange
            DistributedContext.NodeId = "node-1";
            DistributedContext.LeaderNodeId = "node-1";

            // Act & Assert
            DistributedContext.IsLeader.Should().BeTrue();
        }

        [Fact]
        public void IsLeader_WhenNodeIdEmpty_ShouldBeFalse()
        {
            // Arrange
            DistributedContext.NodeId = string.Empty;
            DistributedContext.LeaderNodeId = "node-1";

            // Act & Assert
            DistributedContext.IsLeader.Should().BeFalse();
        }

        [Fact]
        public void IsLeader_WhenLeaderNodeIdEmpty_ShouldBeFalse()
        {
            // Arrange
            DistributedContext.NodeId = "node-1";
            DistributedContext.LeaderNodeId = string.Empty;

            // Act & Assert
            DistributedContext.IsLeader.Should().BeFalse();
        }

        [Fact]
        public void IsLeader_WhenStepDown_ShouldBeFalse()
        {
            // Arrange - 先设为 Leader
            DistributedContext.NodeId = "node-1";
            DistributedContext.LeaderNodeId = "node-1";
            DistributedContext.IsLeader.Should().BeTrue();

            // Act - 模拟降级
            DistributedContext.LeaderNodeId = string.Empty;

            // Assert
            DistributedContext.IsLeader.Should().BeFalse();
        }

        [Fact]
        public void NodeId_SetAndGet_ShouldWork()
        {
            // Arrange & Act
            DistributedContext.NodeId = "test-node";

            // Assert
            DistributedContext.NodeId.Should().Be("test-node");
        }

        [Fact]
        public void IsLeader_WhenDifferentNode_ShouldBeFalse()
        {
            // Arrange
            DistributedContext.NodeId = "node-1";
            DistributedContext.LeaderNodeId = "node-2";

            // Act & Assert
            DistributedContext.IsLeader.Should().BeFalse();
        }
    }
}
