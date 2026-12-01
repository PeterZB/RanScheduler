using Grpc.Core;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Log;
using SqlSugar;
using static RanScheduler.Core.Cluster.ClusterNodeService;

namespace RanScheduler.Core.Cluster;

public class ClusterService : ClusterNodeServiceBase
{
    private readonly ClusterEngine _engine;
    private readonly ClusterNode _clusterNode;
    private readonly IDllFileStore? _dllStore;
    private Server? _server;

    public ClusterService(ClusterEngine engine, ClusterNode clusterNode, IDllFileStore? dllStore = null)
    {
        _engine = engine;
        _clusterNode = clusterNode;
        _dllStore = dllStore;
    }

    private SqlSugarClient GetDb()
    {
        return DbFactory.GetClient();
    }

    public void Start(string address)
    {
        _server = new Server
        {
            Services = { BindService(this) },
            Ports = { new ServerPort("0.0.0.0", ExtractPort(address), ServerCredentials.Insecure) }
        };
        _server.Start();
        LoggerManager.LogSystem(LogLevel.Information,$"[System] gRPC server started on {address}");
    }

    public async Task StopAsync()
    {
        if (_server != null)
        {
            await _server.ShutdownAsync();
            LoggerManager.LogSystem(LogLevel.Information,"[System] gRPC server stopped");
        }
    }

    private int ExtractPort(string address)
    {
        var parts = address.Split(':');
        return int.Parse(parts[^1]);
    }

    public override async Task<RegistrationResult> RegisterWorker(WorkerInfo request, ServerCallContext context)
    {
        try
        {
            LoggerManager.LogSystem(LogLevel.Information,$"[System] Worker {request.NodeId} registering from {request.NodeAddress}");
            
            using var db = GetDb();
            // Update or insert worker node
            var node = await db.Queryable<ClusterNodeEntity>()
                .FirstAsync(x => x.NodeId == request.NodeId);
            
            if (node == null)
            {
                node = new ClusterNodeEntity
                {
                    NodeId = request.NodeId,
                    NodeAddress = request.NodeAddress,
                    NodeRole = (int)NodeRole.Worker,
                    Status = (int)NodeStatus.Online,
                    LastHeartbeat = DateTime.UtcNow,
                    TaskCount = request.TaskCount,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await db.Insertable(node).ExecuteCommandAsync();
            }
            else
            {
                node.Status = (int)NodeStatus.Online;
                node.LastHeartbeat = DateTime.UtcNow;
                node.TaskCount = request.TaskCount;
                node.UpdatedAt = DateTime.UtcNow;
                await db.Updateable(node).ExecuteCommandAsync();
            }

            return new RegistrationResult
            {
                Success = true,
                Message = "Registered successfully",
                LeaderAddress = _clusterNode.NodeAddress
            };
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Failed to register worker {request.NodeId}", ex);
            return new RegistrationResult
            {
                Success = false,
                Message = ex.Message
            };
        }
    }

    public override async Task<HeartbeatResponse> Heartbeat(HeartbeatRequest request, ServerCallContext context)
    {
        try
        {
            using var db = GetDb();
            var node = await db.Queryable<ClusterNodeEntity>()
                .FirstAsync(x => x.NodeId == request.NodeId);
            
            if (node != null)
            {
                // 心跳即自愈：写回 Online，否则被判定失联的节点无法再被派单
                node.Status = (int)NodeStatus.Online;
                node.LastHeartbeat = DateTime.UtcNow;
                node.TaskCount = request.TaskCount;
                if (request.Metrics.Count > 0)
                {
                    node.Metrics = System.Text.Json.JsonSerializer.Serialize(request.Metrics);
                }
                node.UpdatedAt = DateTime.UtcNow;
                await db.Updateable(node).ExecuteCommandAsync();
            }

            return new HeartbeatResponse
            {
                Accepted = true,
                LeaderNodeId = _clusterNode.NodeId
            };
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Heartbeat error for {request.NodeId}", ex);
            return new HeartbeatResponse
            {
                Accepted = false,
                LeaderNodeId = _clusterNode.NodeId
            };
        }
    }

    public override Task<AssignmentAck> AssignJob(JobAssignment request, ServerCallContext context)
    {
        // Leader → Worker 的派单通知。台账行由 Leader 的触发路径按 firing 写入
        // ((job_id, firing_time) 唯一)，这里不能再写，否则同一 occurrence 会出现第二行或覆盖已有行。
        LoggerManager.LogSystem(LogLevel.Information,$"[System] Job {request.JobId} assigned to this node");

        return Task.FromResult(new AssignmentAck
        {
            Accepted = true,
            Message = "Job accepted"
        });
    }

    public override Task<StatusAck> ReportJobStatus(JobStatusReport request, ServerCallContext context)
    {
        // 只做 Leader 侧留痕：台账的完成状态由认领该行的执行者按 assignment_id 定向写入，
        // Leader 按 (job_id, node_id) 回写会与执行者竞争，并可能越过 fencing 覆盖已被回收的行。
        var status = ConvertToAssignmentStatus(request.Status);
        LoggerManager.LogSystem(LogLevel.Information,
            $"[System] Job {request.JobId} reported status: {status} from {request.NodeId} ({request.Message})");

        return Task.FromResult(new StatusAck { Received = true });
    }

    /// <summary>
    /// Converts proto JobExecutionStatus to internal AssignmentStatus
    /// </summary>
    private static AssignmentStatus ConvertToAssignmentStatus(JobExecutionStatus protoStatus)
    {
        return protoStatus switch
        {
            JobExecutionStatus.Success => AssignmentStatus.Completed,
            JobExecutionStatus.Failed => AssignmentStatus.Failed,
            JobExecutionStatus.Cancelled => AssignmentStatus.Failed,
            _ => AssignmentStatus.Assigned
        };
    }

    #region DLL File Transfer

    public override async Task<DllInfoResponse> GetDllInfo(DllInfoRequest request, ServerCallContext context)
    {
        try
        {
            if (_dllStore == null)
            {
                return new DllInfoResponse
                {
                    Exists = false,
                    ErrorMessage = "DLL storage not configured on this node"
                };
            }

            // 取哪一份由存储决定：指定了 file_hash 就取那个版本（任务钉选），否则取当前版本。
            // 这里以前自己扫目录取"最新写入"，而同目录还放着依赖 DLL，于是 Worker 会把依赖当成任务程序集下载下来。
            var info = string.IsNullOrEmpty(request.FileHash)
                ? await _dllStore.GetInfoAsync(request.AssemblyName)
                : await _dllStore.GetInfoAsync(request.AssemblyName, request.FileHash);

            if (info == null)
            {
                return new DllInfoResponse
                {
                    Exists = false,
                    ErrorMessage = string.IsNullOrEmpty(request.FileHash)
                        ? $"Assembly {request.AssemblyName} not found"
                        : $"Assembly {request.AssemblyName} has no version {request.FileHash}"
                };
            }

            return new DllInfoResponse
            {
                Exists = true,
                FileHash = info.FileHash,
                FileSize = info.FileSize
            };
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] ClusterService Failed to get DLL info for {request.AssemblyName}", ex);
            return new DllInfoResponse
            {
                Exists = false,
                ErrorMessage = ex.Message
            };
        }
    }

    public override async Task DownloadDll(DllDownloadRequest request, IServerStreamWriter<DllDownloadChunk> responseStream, ServerCallContext context)
    {
        try
        {
            LoggerManager.LogSystem(LogLevel.Information,$"[System] ClusterService DLL download request from {request.RequesterNodeId} for {request.AssemblyName}");

            if (_dllStore == null)
            {
                await responseStream.WriteAsync(new DllDownloadChunk
                {
                    ErrorMessage = "DLL storage not configured on this node",
                    IsLast = true
                });
                return;
            }

            Stream fileStream;
            try
            {
                fileStream = await _dllStore.DownloadAsync(request.AssemblyName, request.FileHash);
            }
            catch (FileNotFoundException)
            {
                // 只认这个哈希对应的那一份文件：不再退化成"目录里随便挑一个"，
                // 那会把依赖 DLL 当成任务程序集发给 Worker
                await responseStream.WriteAsync(new DllDownloadChunk
                {
                    ErrorMessage = $"DLL file not found: {request.AssemblyName}/{request.FileHash}",
                    IsLast = true
                });
                return;
            }

            using (fileStream)
            {
                const int chunkSize = 64 * 1024; // 64KB chunks
                var buffer = new byte[chunkSize];
                int chunkIndex = 0;
                int bytesRead;

                while ((bytesRead = await fileStream.ReadAsync(buffer, 0, chunkSize)) > 0)
                {
                    var chunk = new DllDownloadChunk
                    {
                        Data = Google.Protobuf.ByteString.CopyFrom(buffer, 0, bytesRead),
                        ChunkIndex = chunkIndex++,
                        IsLast = false
                    };
                    await responseStream.WriteAsync(chunk);
                }

                await responseStream.WriteAsync(new DllDownloadChunk
                {
                    ChunkIndex = chunkIndex,
                    IsLast = true
                });
            }

            LoggerManager.LogSystem(LogLevel.Information,$"[System] ClusterService Successfully streamed {request.AssemblyName} to {request.RequesterNodeId}");
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] ClusterService Failed to download DLL {request.AssemblyName}", ex);
            await responseStream.WriteAsync(new DllDownloadChunk
            {
                ErrorMessage = ex.Message,
                IsLast = true
            });
        }
    }

    #endregion
}
