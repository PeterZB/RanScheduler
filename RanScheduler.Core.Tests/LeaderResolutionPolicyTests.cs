using FluentAssertions;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;
using System;
using System.Collections.Generic;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// Leader 解析与失联判定的行为约定：故障转移后残留的旧 Leader 行不得影响结果。
    /// </summary>
    public class LeaderResolutionPolicyTests
    {
        private static readonly DateTime Now = new DateTime(2026, 9, 12, 10, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan OfflineAfter = TimeSpan.FromSeconds(15);

        private static ClusterNodeEntity Node(
            string id,
            string address,
            NodeRole role,
            NodeStatus status,
            TimeSpan heartbeatAge)
        {
            return new ClusterNodeEntity
            {
                NodeId = id,
                NodeAddress = address,
                NodeRole = (int)role,
                Status = (int)status,
                LastHeartbeat = Now - heartbeatAge,
            };
        }

        [Fact]
        public void SelectLeader_ShouldIgnoreAStaleLeaderRow()
        {
            // 故障转移后：node-01 已死但仍标着 role=Leader 且状态还是 Online（健康检查尚未标记）
            var nodes = new List<ClusterNodeEntity>
            {
                Node("node-01", "localhost:5001", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromSeconds(96)),
                Node("node-02", "localhost:5002", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromSeconds(2)),
                Node("node-03", "localhost:5003", NodeRole.Worker, NodeStatus.Online, TimeSpan.FromSeconds(1)),
            };

            LeaderResolutionPolicy.SelectLeader(nodes, Now, OfflineAfter)!.NodeAddress
                .Should().Be("localhost:5002");
        }

        [Fact]
        public void SelectLeader_ShouldPreferTheFreshestHeartbeat()
        {
            var nodes = new List<ClusterNodeEntity>
            {
                Node("node-01", "localhost:5001", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromSeconds(14)),
                Node("node-02", "localhost:5002", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromSeconds(3)),
            };

            LeaderResolutionPolicy.SelectLeader(nodes, Now, OfflineAfter)!.NodeAddress
                .Should().Be("localhost:5002");
        }

        [Fact]
        public void SelectLeader_ShouldReturnNullWhenNoLeaderIsFresh()
        {
            var nodes = new List<ClusterNodeEntity>
            {
                Node("node-01", "localhost:5001", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromSeconds(96)),
                Node("node-02", "localhost:5002", NodeRole.Worker, NodeStatus.Online, TimeSpan.FromSeconds(1)),
            };

            LeaderResolutionPolicy.SelectLeader(nodes, Now, OfflineAfter).Should().BeNull();
        }

        [Fact]
        public void ShouldMarkOffline_ShouldSuspectAStaleLeaderToo()
        {
            var staleLeader = Node("node-01", "localhost:5001", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromSeconds(96));

            LeaderResolutionPolicy.ShouldMarkOffline(staleLeader, "node-02", Now, OfflineAfter).Should().BeTrue();
        }

        [Fact]
        public void ShouldMarkOffline_ShouldNeverSuspectSelf()
        {
            // Leader 自己正在跑健康检查：即使它的心跳因为数据库抖动看起来过期，也不能把自己标记为离线
            var self = Node("node-01", "localhost:5001", NodeRole.Leader, NodeStatus.Online, TimeSpan.FromMinutes(5));

            LeaderResolutionPolicy.ShouldMarkOffline(self, "node-01", Now, OfflineAfter).Should().BeFalse();
        }

        [Fact]
        public void ShouldMarkOffline_ShouldIgnoreFreshAndAlreadyOfflineNodes()
        {
            var fresh = Node("node-02", "localhost:5002", NodeRole.Worker, NodeStatus.Online, TimeSpan.FromSeconds(2));
            var alreadyOffline = Node("node-03", "localhost:5003", NodeRole.Worker, NodeStatus.Offline, TimeSpan.FromMinutes(5));

            LeaderResolutionPolicy.ShouldMarkOffline(fresh, "node-01", Now, OfflineAfter).Should().BeFalse();
            LeaderResolutionPolicy.ShouldMarkOffline(alreadyOffline, "node-01", Now, OfflineAfter).Should().BeFalse();
        }
    }
}
