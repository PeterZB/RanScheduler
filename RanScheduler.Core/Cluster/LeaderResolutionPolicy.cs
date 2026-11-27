using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;

namespace RanScheduler.Core.Cluster;

/// <summary>
/// Leader 地址的解析规则：把"该连哪个 Leader"从数据库访问中剥离成纯函数，
/// 便于在无 MySQL 的环境下覆盖故障转移后的陈旧行。
/// </summary>
public static class LeaderResolutionPolicy
{
    /// <summary>
    /// 从节点行中选出当前 Leader。
    /// </summary>
    /// <param name="nodes">节点行快照</param>
    /// <param name="nowUtc">当前 UTC 时间</param>
    /// <param name="offlineAfter">心跳超过该时长即视为失联</param>
    /// <returns>当前 Leader 的行；没有可用 Leader 时返回 null</returns>
    /// <remarks>
    /// 只认心跳在窗口内的行。故障转移后 <c>cluster_nodes</c> 里会同时留着已死 Leader 的旧行
    /// （它同样标着 role=Leader，状态在被健康检查标为 Offline 之前都还是 Online），
    /// 不过滤就会把新加入的节点指到死地址上；同一窗口内多个时取心跳最新者。
    /// </remarks>
    public static ClusterNodeEntity? SelectLeader(IEnumerable<ClusterNodeEntity> nodes, DateTime nowUtc, TimeSpan offlineAfter)
    {
        var cutoff = nowUtc - offlineAfter;

        return nodes
            .Where(x => x.NodeRole == (int)NodeRole.Leader && x.LastHeartbeat > cutoff)
            .OrderByDescending(x => x.LastHeartbeat)
            .FirstOrDefault();
    }

    /// <summary>
    /// 判定一个节点是否应被判为失联。
    /// </summary>
    /// <param name="node">节点行快照</param>
    /// <param name="selfNodeId">执行判定的节点；Leader 自己正在跑健康检查，不算失联</param>
    /// <param name="nowUtc">当前 UTC 时间</param>
    /// <param name="offlineAfter">心跳超过该时长即视为失联</param>
    /// <returns>是否应标记为 Offline</returns>
    /// <remarks>
    /// 不按角色过滤：故障转移后已死的旧 Leader 同样是 role=Leader，漏掉它就会在
    /// <c>cluster_nodes</c> 里留下一个永久"在线"的 Leader 行。
    /// </remarks>
    public static bool ShouldMarkOffline(ClusterNodeEntity node, string selfNodeId, DateTime nowUtc, TimeSpan offlineAfter)
    {
        return node.NodeId != selfNodeId
            && node.Status != (int)NodeStatus.Offline
            && nowUtc - node.LastHeartbeat > offlineAfter;
    }
}
