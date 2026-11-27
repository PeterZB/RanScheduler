using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    /// <summary>
    /// 分布式上下文
    /// 提供静态访问当前节点角色信息，用于静态方法中的 Leader 判断
    /// </summary>
    public static class DistributedContext
    {
        public static string NodeId { get; set; } = string.Empty;
        public static string LeaderNodeId { get; set; } = string.Empty;

        /// <summary>
        /// 本节点当前持有的 Leader 任期（来自 cluster_leader_lock.epoch）；未当选或已降级为 0。
        /// 写台账前必须用该值确认任期未失效，避免旧 Leader 继续派单。
        /// </summary>
        public static long LeaderEpoch { get; set; } = 0;

        public static bool IsLeader => !string.IsNullOrEmpty(NodeId) && NodeId == LeaderNodeId;
    }
}
