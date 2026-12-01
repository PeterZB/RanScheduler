using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Job;
using SqlSugar;

namespace RanScheduler.Core.Cluster;

public class ClusterNode
{
    public string NodeId { get; }
    public string NodeAddress { get; }
    public NodeRole Role { get; private set; }
    public NodeStatus Status { get; private set; }
    public DateTime LastHeartbeat { get; private set; }
    public int TaskCount { get; set; }
    public Dictionary<string, object> Metrics { get; set; } = new();

    private readonly ClusterConfig _config;

    public ClusterNode(ISqlSugarClient db, ClusterConfig config)
    {
        _config = config;
        NodeId = config.NodeId ?? Guid.NewGuid().ToString("N");
        NodeAddress = config.NodeAddress;
        Role = NodeRole.Candidate;
        Status = NodeStatus.Online;
        LastHeartbeat = DateTime.UtcNow;
        Metrics = BuildRuntimeMetrics();
    }

    private static Dictionary<string, object> BuildRuntimeMetrics()
    {
        var metrics = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var runtime in RuntimeDetector.GetCached())
        {
            metrics[$"runtime_{runtime.Name}"] = runtime.Available ? runtime.Version : string.Empty;
        }
        return metrics;
    }

    private SqlSugarClient GetDb()
    {
        return DbFactory.GetClient();
    }

    public async Task RegisterAsync()
    {
        var entity = new ClusterNodeEntity
        {
            NodeId = NodeId,
            NodeAddress = NodeAddress,
            NodeRole = (int)Role,
            Status = (int)Status,
            LastHeartbeat = DateTime.UtcNow,
            TaskCount = 0,
            Metrics = System.Text.Json.JsonSerializer.Serialize(Metrics),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        using var db = GetDb();
        await db.Storageable(entity).WhereColumns(x => x.NodeId).ExecuteCommandAsync();
    }

    public async Task UpdateRoleAsync(NodeRole role)
    {
        Role = role;
        using var db = GetDb();
        await db.Updateable<ClusterNodeEntity>()
            .SetColumns(x => x.NodeRole == (int)role)
            .Where(x => x.NodeId == NodeId)
            .ExecuteCommandAsync();
    }

    public async Task UpdateHeartbeatAsync()
    {
        LastHeartbeat = DateTime.UtcNow;
        // 心跳即自愈：曾被判定失联的节点在收到心跳后必须写回 Online，否则会被永久拉黑
        Status = NodeStatus.Online;
        foreach (var item in BuildRuntimeMetrics())
        {
            Metrics[item.Key] = item.Value;
        }
        var metricsJson = System.Text.Json.JsonSerializer.Serialize(Metrics);
        using var db = GetDb();
        await db.Updateable<ClusterNodeEntity>()
            .SetColumns(x => new ClusterNodeEntity
            {
                LastHeartbeat = LastHeartbeat,
                TaskCount = TaskCount,
                Metrics = metricsJson,
                Status = (int)NodeStatus.Online,
                UpdatedAt = DateTime.UtcNow
            })
            .Where(x => x.NodeId == NodeId)
            .ExecuteCommandAsync();
    }

    public async Task<List<ClusterNodeEntity>> GetAllNodesAsync()
    {
        using var db = GetDb();
        return await db.Queryable<ClusterNodeEntity>()
            .Where(x => x.Status != (int)NodeStatus.Offline)
            .ToListAsync();
    }

    public async Task<List<ClusterNodeEntity>> GetHealthyWorkersAsync(TimeSpan timeout)
    {
        var cutoff = DateTime.UtcNow.Subtract(timeout);
        using var db = GetDb();
        return await db.Queryable<ClusterNodeEntity>()
            .Where(x => x.NodeRole == (int)NodeRole.Worker && x.LastHeartbeat > cutoff)
            .ToListAsync();
    }

    public async Task MarkOfflineAsync(string nodeId)
    {
        using var db = GetDb();
        await db.Updateable<ClusterNodeEntity>()
            .SetColumns(x => new ClusterNodeEntity
            {
                Status = (int)NodeStatus.Offline,
                UpdatedAt = DateTime.UtcNow
            })
            .Where(x => x.NodeId == nodeId)
            .ExecuteCommandAsync();
    }
}
