using System;
using System.IO;
using System.Threading.Tasks;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// 从 Leader 节点通过 gRPC 下载 DLL 的存储实现
    /// 用于 Worker 节点从 Leader 获取 DLL 文件
    /// </summary>
    public class RemoteLeaderDllStore : IDllFileStore
    {
        private readonly ClusterGrpcClient _grpcClient;

        public RemoteLeaderDllStore(ClusterGrpcClient grpcClient)
        {
            _grpcClient = grpcClient ?? throw new ArgumentNullException(nameof(grpcClient));
        }

        public Task UploadAsync(string assemblyName, string fileHash, Stream fileStream)
        {
            // Worker 节点不支持上传 DLL 到 Leader
            throw new NotSupportedException("Worker nodes cannot upload DLLs to Leader");
        }

        public async Task<Stream> DownloadAsync(string assemblyName, string fileHash)
        {
            // Create a temporary file to store the downloaded DLL
            var tempPath = Path.Combine(Path.GetTempPath(), $"ran_dll_{assemblyName}_{fileHash}_{Guid.NewGuid()}.tmp");
            
            var success = await _grpcClient.DownloadDllAsync(assemblyName, fileHash, tempPath);
            
            if (!success)
            {
                throw new FileNotFoundException($"Failed to download DLL from Leader: {assemblyName}/{fileHash}");
            }

            // Return a stream that deletes the temp file when disposed
            return new DeleteOnCloseFileStream(tempPath);
        }

        public async Task<bool> ExistsAsync(string assemblyName, string fileHash)
        {
            // 必须带上哈希去问：不区分版本时"存在"回答的是当前版本，
            // 钉住旧版本的任务会在这里得到 true，随后下载才失败
            var info = await _grpcClient.GetDllInfoAsync(assemblyName, fileHash);
            return info?.Exists == true;
        }

        public async Task<DllFileInfo> GetInfoAsync(string assemblyName)
        {
            return await GetInfoAsync(assemblyName, null);
        }

        /// <summary>
        /// 取指定版本的元数据（由 Leader 侧解析）。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希；留空表示当前版本</param>
        /// <returns>元数据；Leader 上没有该版本时为 null</returns>
        public async Task<DllFileInfo> GetInfoAsync(string assemblyName, string fileHash)
        {
            var info = await _grpcClient.GetDllInfoAsync(assemblyName, fileHash);

            if (info == null || !info.Exists)
            {
                return null;
            }

            return new DllFileInfo
            {
                AssemblyName = assemblyName,
                FileHash = info.FileHash,
                FileSize = info.FileSize,
                StoragePath = $"remote://{assemblyName}/{info.FileHash}",
                UploadTime = DateTime.UtcNow
            };
        }

        /// <summary>
        /// Worker 侧不支持按版本删除。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希</param>
        /// <exception cref="NotSupportedException">总是抛出</exception>
        /// <remarks>
        /// 删版本是管理动作，落在 Leader 的存储上（WebAPI 直接改那个共享目录）。
        /// 为它开一条 gRPC 只会让"谁能删引擎里的代码"多一个入口，与 <see cref="DeleteAsync"/> 一致地拒绝。
        /// </remarks>
        public Task<bool> DeleteVersionAsync(string assemblyName, string fileHash)
        {
            throw new NotSupportedException("Worker nodes cannot delete DLL versions from Leader");
        }

        public Task DeleteAsync(string assemblyName)
        {
            // Worker 节点不支持删除 Leader 上的 DLL
            throw new NotSupportedException("Worker nodes cannot delete DLLs from Leader");
        }

        /// <summary>
        /// FileStream that deletes the file when disposed
        /// </summary>
        private class DeleteOnCloseFileStream : FileStream
        {
            private readonly string _path;

            public DeleteOnCloseFileStream(string path) 
                : base(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.DeleteOnClose)
            {
                _path = path;
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                // File will be deleted automatically due to FileOptions.DeleteOnClose
            }
        }
    }
}
