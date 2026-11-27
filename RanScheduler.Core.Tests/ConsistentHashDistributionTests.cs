using FluentAssertions;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace RanScheduler.Core.Tests;

/// <summary>
/// ConsistentHash 派单策略：rendezvous 语义（与顺序无关、节点增减只重映射该节点的任务、跨进程稳定）。
/// </summary>
public class ConsistentHashDistributionTests
{
    private static JobDistributor CreateDistributor()
        => new(null!, new ClusterConfig { DistributionStrategy = "ConsistentHash" });

    private static ClusterNodeEntity Node(string nodeId) => new()
    {
        NodeId = nodeId,
        Status = 0,
        LastHeartbeat = DateTime.UtcNow
    };

    private static TimeJob Job(long jobId) => new(jobId, $"Job{jobId}", "0 0 12 * * ?");

    [Fact]
    public void ResultDoesNotDependOnNodeOrder()
    {
        var distributor = CreateDistributor();
        var nodes = new List<ClusterNodeEntity> { Node("node-01"), Node("node-02"), Node("node-03") };
        var job = Job(179104206431266);

        var expected = distributor.SelectWorkerForJob(job, null, nodes);

        expected.Should().NotBeNull();
        distributor.SelectWorkerForJob(job, null, new List<ClusterNodeEntity> { nodes[2], nodes[0], nodes[1] })
            .Should().Be(expected);
        distributor.SelectWorkerForJob(job, null, new List<ClusterNodeEntity> { nodes[1], nodes[2], nodes[0] })
            .Should().Be(expected);
    }

    [Fact]
    public void SameInputIsStableAcrossCalls()
    {
        var distributor = CreateDistributor();
        var nodes = new List<ClusterNodeEntity> { Node("node-01"), Node("node-02"), Node("node-03") };
        var job = Job(424242);

        var first = distributor.SelectWorkerForJob(job, null, nodes);
        for (var i = 0; i < 5; i++)
        {
            distributor.SelectWorkerForJob(job, null, nodes).Should().Be(first);
        }
    }

    [Fact]
    public void RemovingANodeOnlyRemapsJobsThatWereOnIt()
    {
        var distributor = CreateDistributor();
        var three = new List<ClusterNodeEntity> { Node("node-01"), Node("node-02"), Node("node-03") };
        var two = new List<ClusterNodeEntity> { three[0], three[1] };
        var jobs = Enumerable.Range(0, 500).Select(index => Job(1_000 + index)).ToList();

        var before = jobs.Select(job => distributor.SelectWorkerForJob(job, null, three)!).ToList();
        var after = jobs.Select(job => distributor.SelectWorkerForJob(job, null, two)!).ToList();

        // 先确认样例确实覆盖了被移除的节点，否则这条断言是空的
        before.Should().Contain("node-03");

        for (var i = 0; i < jobs.Count; i++)
        {
            if (before[i] != "node-03")
            {
                after[i].Should().Be(before[i]);
            }
        }
    }

    [Fact]
    public void JobsSpreadRoughlyEvenlyAcrossNodes()
    {
        var distributor = CreateDistributor();
        var nodes = new List<ClusterNodeEntity> { Node("node-01"), Node("node-02"), Node("node-03") };

        var counts = Enumerable.Range(0, 900)
            .Select(index => distributor.SelectWorkerForJob(Job(index + 1), null, nodes)!)
            .GroupBy(nodeId => nodeId)
            .ToDictionary(group => group.Key, group => group.Count());

        counts.Should().HaveCount(3);
        counts.Values.Should().OnlyContain(count => count > 900 / 3 / 2);
    }

    [Fact]
    public void JobIdWhoseLongHashIsIntMinValueDoesNotThrow()
    {
        var distributor = CreateDistributor();
        // 0x8000_0000 的 long.GetHashCode() 正好是 int.MinValue：旧的取模实现会在 Math.Abs 上抛 OverflowException
        var job = Job(0x8000_0000L);
        var nodes = new List<ClusterNodeEntity> { Node("node-01"), Node("node-02") };

        var action = () => distributor.SelectWorkerForJob(job, null, nodes);

        action.Should().NotThrow();
    }
}
