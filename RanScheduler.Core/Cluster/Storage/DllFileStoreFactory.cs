using System;
using RanScheduler.Core.Config;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// Dll 文件存储工厂
    /// </summary>
    /// <remarks>
    /// 目前只有共享目录一种实现，因为引擎的分发链路只认它：Leader 直接把该目录下的文件按 gRPC
    /// 发给 Worker，Worker 用 <c>RemoteLeaderDllStore</c> 接收。Http 与 Minio 曾经"配置里写着、
    /// 校验也放行"，但前者没有任何调用方、后者的方法体是空的——配上去只会静默地什么都发不出去。
    /// 新增后端要同时做三件事：实现 <see cref="IDllFileStore"/>、把它接进
    /// <c>ClusterEngine</c>/<c>ClusterService</c> 的取文件路径、再放开 <c>ConfigValidator</c> 的类型校验。
    /// </remarks>
    public static class DllFileStoreFactory
    {
        public static IDllFileStore Create(DllStorageConfig config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            LoggerManager.LogSystem(LogLevel.Information,$"[System] DllStoreFactory Creating {config.Type} storage");

            return config.Type?.ToLower() switch
            {
                "sharedfolder" => CreateSharedFolderStore(config),
                "http" => throw new NotSupportedException(
                    "Http storage is not implemented in the engine: workers fetch DLLs from the leader over gRPC, " +
                    "and the leader serves the shared folder directly."),
                "minio" => throw new NotSupportedException(
                    "MinIO storage is not implemented in the engine. Use 'SharedFolder'."),
                _ => throw new NotSupportedException($"Unsupported storage type: {config.Type}")
            };
        }

        private static IDllFileStore CreateSharedFolderStore(DllStorageConfig config)
        {
            var path = GetConfigValue(config, "path");
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("SharedFolder storage requires 'path' config");
            }

            return new SharedFolderDllStore(path);
        }

        private static string GetConfigValue(DllStorageConfig config, string key)
        {
            return config.Config.TryGetValue(key, out var value) ? value : null;
        }
    }
}
