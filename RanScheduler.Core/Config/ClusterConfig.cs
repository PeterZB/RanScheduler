using System.ComponentModel.DataAnnotations;
using YamlDotNet.Serialization;

namespace RanScheduler.Core.Config;

public class ClusterConfig
{
    [YamlMember(Alias = "node_id")]
    public string? NodeId { get; set; }

    [Required]
    [YamlMember(Alias = "node_address")]
    public string NodeAddress { get; set; } = string.Empty;

    [Required]
    [YamlMember(Alias = "nodes")]
    public List<string> Nodes { get; set; } = new();

    [YamlMember(Alias = "heartbeat_interval")]
    public int HeartbeatInterval { get; set; } = 5;

    [YamlMember(Alias = "election_timeout")]
    public int ElectionTimeout { get; set; } = 30;

    /// <summary>
    /// 节点被判定为疑似离线的时长（秒）：心跳超过该时长未更新即视为失联，其名下分配会被重新投递。
    /// </summary>
    [YamlMember(Alias = "node_offline_seconds")]
    public int NodeOfflineSeconds { get; set; } = 15;

    /// <summary>
    /// 分配租约（秒）：Assigned/Executing 行超过该时长既未完成也未推进，即视为失联并重新投递。
    /// 必须大于最长任务执行时间，否则健康节点上仍在运行的任务会被重复派发。
    /// </summary>
    [YamlMember(Alias = "assignment_lease_seconds")]
    public int AssignmentLeaseSeconds { get; set; } = 300;

    /// <summary>
    /// 分配最大重试次数（首次投递之外）。重投一次记一次，用尽后该 firing 置为 Failed 并停止重试。
    /// </summary>
    [YamlMember(Alias = "max_assignment_retries")]
    public int MaxAssignmentRetries { get; set; } = 3;

    /// <summary>
    /// 过期分配宽限（秒）：firing 时刻早于 now - grace 仍未开始的 Assigned 行，
    /// 视为错过窗口，直接置为 Failed 且用尽重试预算，避免恢复时重放数天前的触发。
    /// </summary>
    [YamlMember(Alias = "assignment_misfire_grace_seconds")]
    public int AssignmentMisfireGraceSeconds { get; set; } = 300;

    /// <summary>
    /// gRPC 一元调用超时（秒）：Leader 失联时 Worker 不会永久挂起在调用上。
    /// </summary>
    [YamlMember(Alias = "grpc_call_timeout_seconds")]
    public int GrpcCallTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// DLL 流式下载超时（秒）。下载按流式读取，需要独立于一元调用的宽松超时。
    /// </summary>
    [YamlMember(Alias = "dll_download_timeout_seconds")]
    public int DllDownloadTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// 存储端版本保留：每个程序集最多保留最近 N 个版本（默认 5；0 表示只保留最新版本 + 被钉选的版本）。
    /// 只裁剪按内容哈希命名的版本文件，被 <c>JobAssemblyHash</c> 钉选的版本永不删除。
    /// </summary>
    [YamlMember(Alias = "dll_versions_to_keep")]
    public int DllVersionsToKeep { get; set; } = 5;

    [YamlMember(Alias = "distribution_strategy")]
    public string DistributionStrategy { get; set; } = "LeastTasks";

    [YamlMember(Alias = "dll_storage")]
    public DllStorageConfig DllStorage { get; set; }
}

public class DllStorageConfig
{
    [YamlMember(Alias = "type")]
    public string Type { get; set; }  // 只支持 SharedFolder，见 DllFileStoreFactory

    [YamlMember(Alias = "config")]
    public Dictionary<string, string> Config { get; set; } = new();
}

public enum NodeRole
{
    Worker = 0,
    Leader = 1,
    Candidate = 2
}

public enum NodeStatus
{
    Online = 0,
    Offline = 1,
    Suspected = 2
}

public enum AssignmentStatus
{
    Assigned = 0,
    Executing = 1,
    Completed = 2,
    Failed = 3
}

public enum DistributionStrategy
{
    RoundRobin,
    LeastTasks,
    ConsistentHash,
    Random
}
