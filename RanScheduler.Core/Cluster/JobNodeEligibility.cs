using System.Linq;

namespace RanScheduler.Core.Cluster;

/// <summary>
/// 任务与节点的匹配规则：把 <c>AllowedNodes</c> 的判定抽成纯函数，
/// 供 Leader 派单与 Worker 执行前检查共用同一套语义。
/// </summary>
public static class JobNodeEligibility
{
    /// <summary>
    /// 判定任务是否允许在指定节点上执行。
    /// </summary>
    /// <param name="allowedNodes">允许执行的节点，逗号分隔；未设置表示任意节点</param>
    /// <param name="nodeId">待判定的节点</param>
    /// <returns>是否允许在该节点执行</returns>
    public static bool IsEligible(string? allowedNodes, string nodeId)
    {
        // 未设置（含只写了空白）视为不限节点：否则空白串会被拆成空节点名，
        // 结果是任何节点都不匹配，任务静默地永远不执行
        if (string.IsNullOrWhiteSpace(allowedNodes))
        {
            return true;
        }

        return allowedNodes
            .Split(',')
            .Select(n => n.Trim())
            .Contains(nodeId);
    }
}
