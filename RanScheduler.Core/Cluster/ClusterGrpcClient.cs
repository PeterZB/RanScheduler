using Grpc.Core;
using RanScheduler.Core.Config;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Cluster;

public class ClusterGrpcClient : IDisposable
{
    private Channel? _channel;
    private ClusterNodeService.ClusterNodeServiceClient? _client;
    private readonly string _leaderAddress;
    private readonly string _nodeId;
    private readonly string _nodeAddress;
    private readonly int _callTimeoutSeconds;
    private readonly int _downloadTimeoutSeconds;

    public ClusterGrpcClient(string leaderAddress, string nodeId, string nodeAddress, ClusterConfig config)
    {
        _leaderAddress = leaderAddress;
        _nodeId = nodeId;
        _nodeAddress = nodeAddress;
        _callTimeoutSeconds = config.GrpcCallTimeoutSeconds;
        _downloadTimeoutSeconds = config.DllDownloadTimeoutSeconds;
    }

    /// <summary>
    /// 一元调用的截止时间：Leader 失联时调用会以 DeadlineExceeded 结束，而不是无限挂起。
    /// </summary>
    private DateTime CallDeadline => DateTime.UtcNow.AddSeconds(_callTimeoutSeconds);

    /// <summary>
    /// 流式下载的截止时间：按流长度给足预算，同样不能无限等待。
    /// </summary>
    private DateTime DownloadDeadline => DateTime.UtcNow.AddSeconds(_downloadTimeoutSeconds);

    public async Task ConnectAsync()
    {
        try
        {
            _channel = new Channel(_leaderAddress, ChannelCredentials.Insecure);
            _client = new ClusterNodeService.ClusterNodeServiceClient(_channel);
            
            // Wait for channel to be ready（带截止时间，Leader 不可达时不阻塞启动流程）
            await _channel.ConnectAsync(CallDeadline);
            LoggerManager.LogSystem(LogLevel.Information,$"[System] Connected to Leader at {_leaderAddress}");
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Failed to connect to Leader at {_leaderAddress}", ex);
            throw;
        }
    }

    public async Task<RegistrationResult> RegisterAsync(int taskCount = 0)
    {
        if (_client == null) throw new InvalidOperationException("Client not connected");

        var request = new WorkerInfo
        {
            NodeId = _nodeId,
            NodeAddress = _nodeAddress,
            TaskCount = taskCount
        };

        try
        {
            return await _client.RegisterWorkerAsync(request, deadline: CallDeadline);
        }
        catch (RpcException ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Registration failed: {ex.Status.Detail}", ex);
            return new RegistrationResult { Success = false, Message = ex.Message };
        }
    }

    public async Task<HeartbeatResponse> SendHeartbeatAsync(int taskCount, Dictionary<string, string>? metrics = null)
    {
        if (_client == null) throw new InvalidOperationException("Client not connected");

        var request = new HeartbeatRequest
        {
            NodeId = _nodeId,
            TaskCount = taskCount
        };

        if (metrics != null)
        {
            foreach (var metric in metrics)
            {
                request.Metrics[metric.Key] = metric.Value;
            }
        }

        try
        {
            return await _client.HeartbeatAsync(request, deadline: CallDeadline);
        }
        catch (RpcException ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Heartbeat failed: {ex.Status.Detail}", ex);
            return new HeartbeatResponse { Accepted = false };
        }
    }

    public async Task ReportJobStatusAsync(long jobId, JobExecutionStatus status, string? message = null, long executionTimeMs = 0)
    {
        if (_client == null) throw new InvalidOperationException("Client not connected");

        var request = new JobStatusReport
        {
            JobId = jobId,
            NodeId = _nodeId,
            Status = status,
            Message = message ?? "",
            ExecutionTimeMs = executionTimeMs
        };

        try
        {
            await _client.ReportJobStatusAsync(request, deadline: CallDeadline);
        }
        catch (RpcException ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Failed to report job status: {ex.Status.Detail}", ex);
        }
    }

    public async Task<AssignmentAck> AcceptJobAsync(JobAssignment assignment)
    {
        if (_client == null) throw new InvalidOperationException("Client not connected");

        try
        {
            return await _client.AssignJobAsync(assignment, deadline: CallDeadline);
        }
        catch (RpcException ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Failed to accept job: {ex.Status.Detail}", ex);
            return new AssignmentAck { Accepted = false, Message = ex.Message };
        }
    }

    #region DLL File Transfer

    /// <summary>
    /// Get DLL information from Leader
    /// </summary>
    /// <param name="assemblyName">程序集名</param>
    /// <param name="fileHash">要查询的版本（内容哈希）；留空表示当前版本</param>
    public async Task<DllInfoResponse?> GetDllInfoAsync(string assemblyName, string? fileHash = null)
    {
        if (_client == null) throw new InvalidOperationException("Client not connected");

        try
        {
            var request = new DllInfoRequest { AssemblyName = assemblyName, FileHash = fileHash ?? string.Empty };
            return await _client.GetDllInfoAsync(request, deadline: CallDeadline);
        }
        catch (RpcException ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] Failed to get DLL info for {assemblyName}: {ex.Status.Detail}", ex);
            return null;
        }
    }

    /// <summary>
    /// Download DLL file from Leader
    /// </summary>
    public async Task<bool> DownloadDllAsync(string assemblyName, string fileHash, string outputPath)
    {
        if (_client == null) throw new InvalidOperationException("Client not connected");

        try
        {
            LoggerManager.LogSystem(LogLevel.Information,$"[System] GrpcClient Downloading {assemblyName} from Leader...");

            var request = new DllDownloadRequest
            {
                AssemblyName = assemblyName,
                FileHash = fileHash,
                RequesterNodeId = _nodeId
            };

            var responseStream = _client.DownloadDll(request, deadline: DownloadDeadline);
            var tempPath = outputPath + ".tmp";

            using var fileStream = File.Create(tempPath);
            int lastChunkIndex = -1;

            while (await responseStream.ResponseStream.MoveNext())
            {
                var chunk = responseStream.ResponseStream.Current;

                if (!string.IsNullOrEmpty(chunk.ErrorMessage))
                {
                    LoggerManager.LogSystem(LogLevel.Error,$"[System] GrpcClient Download error: {chunk.ErrorMessage}");
                    fileStream.Close();
                    File.Delete(tempPath);
                    return false;
                }

                if (chunk.Data != null && chunk.Data.Length > 0)
                {
                    await fileStream.WriteAsync(chunk.Data.ToByteArray());
                    lastChunkIndex = chunk.ChunkIndex;
                }

                if (chunk.IsLast)
                {
                    break;
                }
            }

            fileStream.Close();

            // Move temp file to final location
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
            File.Move(tempPath, outputPath);

            LoggerManager.LogSystem(LogLevel.Information,$"[System] GrpcClient Successfully downloaded {assemblyName} ({lastChunkIndex + 1} chunks)");
            return true;
        }
        catch (Exception ex)
        {
            LoggerManager.LogSystem(LogLevel.Error,$"[System] GrpcClient Failed to download DLL {assemblyName}", ex);
            return false;
        }
    }

    #endregion

    public void Dispose()
    {
        _channel?.ShutdownAsync().Wait();
        LoggerManager.LogSystem(LogLevel.Information,"[System] gRPC client disconnected");
    }
}
