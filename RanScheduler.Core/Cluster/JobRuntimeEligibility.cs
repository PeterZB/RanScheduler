using System.Text.Json;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Job;
using RanScheduler.Job;

namespace RanScheduler.Core.Cluster;

/// <summary>
/// 外部语言任务与节点能力的匹配规则。
///
/// Worker 心跳把检测结果写入 cluster_nodes.metrics：
///   runtime_python = "Python 3.14.8" 或空串
///   runtime_java   = "openjdk version ..." 或空串
///   runtime_go     = "binary mode" 或 "go version ..."
///
/// 缺少对应 key 的旧节点视为“未知”，继续允许派单，避免升级期间把任务全部卡住。
/// </summary>
public static class JobRuntimeEligibility
{
    public static string? RequiredRuntime(JobType? type) => type switch
    {
        JobType.PythonScript => "python",
        JobType.Java => "java",
        JobType.Go => "go",
        _ => null,
    };

    public static bool IsEligible(IJob? job, ClusterNodeEntity node)
        => job == null || IsEligible(job.JobSourceType, node.Metrics);

    public static bool IsEligible(JobType? type, string? metricsJson)
    {
        var runtime = RequiredRuntime(type);
        if (runtime == null)
        {
            return true;
        }

        var metrics = ParseMetrics(metricsJson);
        var key = $"runtime_{runtime}";
        if (!metrics.TryGetValue(key, out var value))
        {
            // 升级前的老节点没有能力字段：未知不等于不可用。
            return true;
        }

        return !string.IsNullOrWhiteSpace(value);
    }

    public static string? GetRuntimeVersion(JobType? type, string? metricsJson)
    {
        var runtime = RequiredRuntime(type);
        if (runtime == null)
        {
            return null;
        }

        var metrics = ParseMetrics(metricsJson);
        return metrics.TryGetValue($"runtime_{runtime}", out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;
    }

    private static Dictionary<string, string> ParseMetrics(string? metricsJson)
    {
        if (string.IsNullOrWhiteSpace(metricsJson))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(metricsJson)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
