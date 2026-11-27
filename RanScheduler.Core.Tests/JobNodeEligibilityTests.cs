using FluentAssertions;
using RanScheduler.Core.Cluster;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// AllowedNodes 的判定约定：Leader 派单与 Worker 执行前检查共用同一套语义。
    /// </summary>
    public class JobNodeEligibilityTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void IsEligible_ShouldTreatAnUnsetListAsAnyNode(string? allowedNodes)
        {
            // 空白串若按"设置了限制"处理，会被拆成空节点名，结果是任何节点都不匹配、任务永不执行
            JobNodeEligibility.IsEligible(allowedNodes, "node-01").Should().BeTrue();
            JobNodeEligibility.IsEligible(allowedNodes, "node-02").Should().BeTrue();
        }

        [Theory]
        [InlineData("node-01", "node-01")]
        [InlineData("node-01,node-02", "node-02")]
        [InlineData("node-01, node-02", "node-02")]
        [InlineData(" node-01 , node-02 ", "node-01")]
        public void IsEligible_ShouldAcceptListedNodes(string allowedNodes, string nodeId)
        {
            JobNodeEligibility.IsEligible(allowedNodes, nodeId).Should().BeTrue();
        }

        [Theory]
        [InlineData("node-01", "node-02")]
        [InlineData("node-01,node-02", "node-03")]
        [InlineData("node-01", "node-011")]
        public void IsEligible_ShouldRejectUnlistedNodes(string allowedNodes, string nodeId)
        {
            JobNodeEligibility.IsEligible(allowedNodes, nodeId).Should().BeFalse();
        }
    }
}
