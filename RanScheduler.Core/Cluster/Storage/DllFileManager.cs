using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// Dll 文件管理器
    /// 负责本地缓存管理和从远程存储下载
    /// </summary>
    public class DllFileManager
    {
        /// <summary>
        /// 已加载的程序集实例，键为 <c>{assemblyName}/{hash}</c>。
        /// </summary>
        /// <remarks>
        /// 两个理由必须自己按版本缓存、并用 <see cref="Assembly.LoadFile(string)"/> 加载：
        /// <list type="number">
        /// <item>同一个程序集的两个版本内容不同、程序集标识却相同（名字与版本号一致），
        /// <c>Assembly.LoadFrom</c> 按标识解析，第二次会直接报 "Assembly with same name is already loaded"；
        /// 钉选的意义就是让两版并存，因此要按文件隔离加载。</item>
        /// <item>按版本缓存后，同一条任务的后续执行复用同一实例，不会每次执行都重新加载一份。</item>
        /// </list>
        /// </remarks>
        private static readonly ConcurrentDictionary<string, Assembly> LoadedAssemblies = new();

        private readonly IDllFileStore _fileStore;
        private readonly string _localCachePath;

        public DllFileManager(IDllFileStore fileStore, string localCachePath)
        {
            _fileStore = fileStore;
            _localCachePath = localCachePath;
            
            // 确保本地缓存目录存在
            if (!Directory.Exists(_localCachePath))
            {
                Directory.CreateDirectory(_localCachePath);
            }
        }

        /// <summary>
        /// 确保 Dll 文件已加载（懒加载 + 缓存）
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="assemblyHash">
        /// 钉选的版本（内容哈希）；留空表示跟随存储里的当前版本
        /// </param>
        /// <remarks>
        /// 本地文件路径完全由 <paramref name="assemblyName"/> 与哈希决定，
        /// 内容寻址比版本号更强，因此不需要调用方再传版本提示。
        /// 钉选版本时必须按那个哈希取：取"当前版本"会让钉选形同虚设。
        /// </remarks>
        public async Task<Assembly> EnsureDllLoadedAsync(string assemblyName, string? assemblyHash = null)
        {
            var fileInfo = await ResolveVersionAsync(assemblyName, assemblyHash);
            if (fileInfo == null)
            {
                throw new FileNotFoundException(DescribeMissingVersion(assemblyName, assemblyHash));
            }

            var expectedHash = fileInfo.FileHash;
            var localPath = GetLocalPath(assemblyName, expectedHash);
            
            // 检查本地缓存
            if (File.Exists(localPath))
            {
                var localHash = await CalculateHashAsync(localPath);
                if (localHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    LoggerManager.LogSystem(LogLevel.Information,$"[System] DllManager Using cached {assemblyName} (hash: {expectedHash.Substring(0, 16)}...)");
                    return LoadVersion(assemblyName, expectedHash, localPath);
                }
                
                // 哈希不匹配，删除旧文件
                LoggerManager.LogSystem(LogLevel.Warning,$"[System] DllManager Hash mismatch for {assemblyName}, re-downloading");
                File.Delete(localPath);
            }

            // 从远程存储下载
            LoggerManager.LogSystem(LogLevel.Information,$"[System] DllManager Downloading {assemblyName} ({fileInfo.FileSize} bytes)...");
            await DownloadDllAsync(assemblyName, expectedHash, localPath);

            // 加载并返回
            return LoadVersion(assemblyName, expectedHash, localPath);
        }

        /// <summary>
        /// 预加载 Dll（后台下载到缓存）
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="assemblyHash">钉选的版本（内容哈希）；留空表示当前版本</param>
        public async Task PreloadDllAsync(string assemblyName, string? assemblyHash = null)
        {
            var fileInfo = await ResolveVersionAsync(assemblyName, assemblyHash);
            if (fileInfo == null)
            {
                LoggerManager.LogSystem(LogLevel.Warning,$"[System] DllManager Cannot preload {assemblyName}: {DescribeMissingVersion(assemblyName, assemblyHash)}");
                return;
            }

            var expectedHash = fileInfo.FileHash;
            var localPath = GetLocalPath(assemblyName, expectedHash);
            
            if (File.Exists(localPath))
            {
                var localHash = await CalculateHashAsync(localPath);
                if (localHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    return; // 已缓存且有效
                }
                File.Delete(localPath);
            }

            LoggerManager.LogSystem(LogLevel.Information,$"[System] DllManager Preloading {assemblyName} ({fileInfo.FileSize} bytes)...");
            await DownloadDllAsync(assemblyName, expectedHash, localPath);
        }

        /// <summary>
        /// 检查本地缓存是否有效（哈希取自远程存储的文件信息）
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="assemblyHash">钉选的版本；留空表示当前版本</param>
        public async Task<bool> IsCachedAsync(string assemblyName, string? assemblyHash = null)
        {
            var fileInfo = await ResolveVersionAsync(assemblyName, assemblyHash);
            if (fileInfo == null)
            {
                return false;
            }

            var expectedHash = fileInfo.FileHash;
            var localPath = GetLocalPath(assemblyName, expectedHash);
            if (!File.Exists(localPath))
            {
                return false;
            }

            var localHash = await CalculateHashAsync(localPath);
            return localHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 清理过期缓存，保留仍被任务钉选的版本。
        /// </summary>
        /// <param name="maxAge">超过这个"最后访问"时长的版本才会被删除</param>
        /// <param name="protectedHashes">必须保留的内容哈希（本节点任务钉选的版本）；null 表示不保护</param>
        /// <returns>实际删除的文件数</returns>
        /// <remarks>
        /// 缓存按 <c>{assemblyName}/{hash}.dll</c> 组织，删的是单个版本文件而不是目录：
        /// 同一程序集的其它版本、以及目录里的依赖文件都不动。正在被进程加载的文件在 Windows 上
        /// 删不掉（<see cref="FileInfo.Delete"/> 抛异常），这里记一条 warning 留待下一轮，不影响其余文件。
        /// </remarks>
        public Task<int> CleanupCacheAsync(TimeSpan maxAge, IReadOnlySet<string>? protectedHashes = null)
        {
            var cutoff = DateTime.Now - maxAge;
            var deleted = 0;

            foreach (var dir in Directory.GetDirectories(_localCachePath))
            {
                foreach (var file in Directory.GetFiles(dir, "*.dll"))
                {
                    var version = Path.GetFileNameWithoutExtension(file);
                    if (protectedHashes != null && protectedHashes.Contains(version))
                    {
                        continue;
                    }

                    var fileInfo = new FileInfo(file);
                    if (fileInfo.LastAccessTime >= cutoff)
                    {
                        continue;
                    }

                    try
                    {
                        fileInfo.Delete();
                        deleted++;
                        LoggerManager.LogSystem(LogLevel.Information,$"[System] DllManager Cleaned up old cache: {file}");
                    }
                    catch (Exception ex)
                    {
                        LoggerManager.LogSystem(LogLevel.Warning,$"[System] DllManager Failed to cleanup {file}: {ex.Message}");
                    }
                }
            }

            return Task.FromResult(deleted);
        }

        /// <summary>
        /// 按版本加载程序集，同版本只加载一次。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希</param>
        /// <param name="localPath">本地缓存路径</param>
        /// <returns>该版本的程序集实例</returns>
        private static Assembly LoadVersion(string assemblyName, string fileHash, string localPath)
        {
            return LoadedAssemblies.GetOrAdd(
                $"{assemblyName}/{fileHash}",
                _ => Assembly.LoadFile(localPath));
        }

        /// <summary>
        /// 解析要用的那一份文件：指定了钉选哈希就取那个版本，否则取当前版本。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="assemblyHash">钉选的版本；留空表示当前版本</param>
        /// <returns>文件信息；存储里没有对应版本时为 null</returns>
        private async Task<DllFileInfo> ResolveVersionAsync(string assemblyName, string? assemblyHash)
        {
            return string.IsNullOrWhiteSpace(assemblyHash)
                ? await _fileStore.GetInfoAsync(assemblyName)
                : await _fileStore.GetInfoAsync(assemblyName, assemblyHash);
        }

        /// <summary>
        /// 找不到版本时说明差别：是程序集不在存储里，还是钉选的那个版本已经不在。
        /// </summary>
        private static string DescribeMissingVersion(string assemblyName, string? assemblyHash) =>
            string.IsNullOrWhiteSpace(assemblyHash)
                ? $"Dll file not found in remote store: {assemblyName}"
                : $"Dll version {assemblyHash} of {assemblyName} is not in the remote store; " +
                  "re-upload that version or point the job at an existing one.";

        private async Task DownloadDllAsync(string assemblyName, string expectedHash, string localPath)
        {
            // 检查远程存储是否存在
            if (!await _fileStore.ExistsAsync(assemblyName, expectedHash))
            {
                throw new FileNotFoundException(
                    $"Dll file not found in remote store: {assemblyName}/{expectedHash}");
            }

            // 下载文件
            using var remoteStream = await _fileStore.DownloadAsync(assemblyName, expectedHash);
            
            // 确保目录存在
            var directory = Path.GetDirectoryName(localPath);
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 先下载到临时文件
            var tempPath = localPath + ".tmp";
            using (var fileStream = File.Create(tempPath))
            {
                await remoteStream.CopyToAsync(fileStream);
            }

            // 校验哈希
            var downloadedHash = await CalculateHashAsync(tempPath);
            if (!downloadedHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(tempPath);
                throw new InvalidOperationException(
                    $"Hash mismatch for {assemblyName}. Expected: {expectedHash}, Got: {downloadedHash}");
            }

            // 移动到最终位置
            if (File.Exists(localPath))
            {
                File.Delete(localPath);
            }
            File.Move(tempPath, localPath);
            
            LoggerManager.LogSystem(LogLevel.Information,$"[System] DllManager Downloaded {assemblyName} to {localPath}");
        }

        private string GetLocalPath(string assemblyName, string hash)
        {
            // 按 assembly/hash 组织目录结构
            return Path.Combine(_localCachePath, assemblyName, $"{hash}.dll");
        }

        private async Task<string> CalculateHashAsync(string filePath)
        {
            using var sha256 = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            var hash = await sha256.ComputeHashAsync(stream);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }
}
