using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using RanScheduler.Core.Log;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// 共享文件夹 Dll 存储实现
    /// </summary>
    public class SharedFolderDllStore : IDllFileStore
    {
        private readonly string _basePath;

        public SharedFolderDllStore(string basePath)
        {
            _basePath = basePath;
            if (!Directory.Exists(_basePath))
            {
                Directory.CreateDirectory(_basePath);
            }
        }

        /// <summary>
        /// 共享目录的根路径（目录即程序集名）。
        /// </summary>
        public string BasePath => _basePath;

        public async Task UploadAsync(string assemblyName, string fileHash, Stream fileStream)
        {
            var filePath = GetFilePath(assemblyName, fileHash);
            var directory = Path.GetDirectoryName(filePath);
            
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var fileStreamOut = File.Create(filePath);
            await fileStream.CopyToAsync(fileStreamOut);
            
            LoggerManager.LogSystem(LogLevel.Information, $"[System] SharedFolder Uploaded {assemblyName} to {filePath}");
        }

        public async Task<Stream> DownloadAsync(string assemblyName, string fileHash)
        {
            var filePath = GetFilePath(assemblyName, fileHash);
            
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException($"Dll file not found: {filePath}");
            }

            // 返回文件流，调用者负责关闭
            return File.OpenRead(filePath);
        }

        public Task<bool> ExistsAsync(string assemblyName, string fileHash)
        {
            var filePath = GetFilePath(assemblyName, fileHash);
            return Task.FromResult(File.Exists(filePath));
        }

        public Task<DllFileInfo> GetInfoAsync(string assemblyName)
        {
            var info = GetInfoCore(assemblyName);
            return Task.FromResult(info);
        }

        /// <summary>
        /// 取指定版本的元数据。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希</param>
        /// <returns>该版本的元数据；目录里没有这个文件时为 null</returns>
        public Task<DllFileInfo> GetInfoAsync(string assemblyName, string fileHash)
        {
            if (string.IsNullOrWhiteSpace(fileHash))
            {
                return GetInfoAsync(assemblyName);
            }

            var filePath = GetFilePath(assemblyName, fileHash);
            if (!File.Exists(filePath))
            {
                return Task.FromResult<DllFileInfo>(null);
            }

            var file = new FileInfo(filePath);
            return Task.FromResult(new DllFileInfo
            {
                AssemblyName = assemblyName,
                FileHash = fileHash.ToLowerInvariant(),
                FileSize = file.Length,
                StoragePath = file.FullName,
                UploadTime = file.LastWriteTime
            });
        }

        /// <summary>
        /// 列出该程序集在存储里的全部版本，最新写入的排在前面。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <returns>版本清单；目录不存在时为空</returns>
        /// <remarks>
        /// 只列属于该程序集的文件（按元数据里的程序集名过滤）：同一目录里通常还放着依赖 DLL。
        /// 版本号取自文件内容哈希，因此每次改动都是一个新版本，不会被覆盖。
        /// </remarks>
        public Task<IReadOnlyList<DllFileInfo>> ListVersionsAsync(string assemblyName)
        {
            var directory = Path.Combine(_basePath, assemblyName);
            if (!Directory.Exists(directory))
            {
                return Task.FromResult<IReadOnlyList<DllFileInfo>>(Array.Empty<DllFileInfo>());
            }

            var versions = new List<DllFileInfo>();
            foreach (var path in Directory.GetFiles(directory, "*.dll"))
            {
                var identity = DllAssemblyMetadata.ReadIdentity(path);
                if (identity == null || !string.Equals(identity.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var file = new FileInfo(path);
                versions.Add(new DllFileInfo
                {
                    AssemblyName = assemblyName,
                    // 文件名就是哈希（上传与 build.ps1 都按这个规则写），内容哈希兜底旧的命名
                    FileHash = Path.GetFileNameWithoutExtension(path).Length == 64
                        ? Path.GetFileNameWithoutExtension(path).ToLowerInvariant()
                        : CalculateHash(path),
                    FileSize = file.Length,
                    StoragePath = file.FullName,
                    UploadTime = file.LastWriteTime
                });
            }

            return Task.FromResult<IReadOnlyList<DllFileInfo>>(
                versions.OrderByDescending(v => v.UploadTime).ToList());
        }

        /// <summary>
        /// 取该程序集当前对外提供的那一份文件。
        /// </summary>
        /// <remarks>
        /// 目录里既有主程序集的多个历史版本（按哈希命名），也有同目录存放的依赖 DLL。
        /// 只按"最新写入"挑会挑中依赖（例如 build.ps1 在主程序集之后复制 <c>RanScheduler.Job.dll</c>），
        /// 于是 Worker 会把依赖当成任务程序集下载下来，执行时才以类型找不到收场。
        /// 因此先按元数据里的程序集名与目录名匹配，只有都对不上时才退化成"最新那份"。
        /// </remarks>
        private DllFileInfo GetInfoCore(string assemblyName)
        {
            var directory = Path.Combine(_basePath, assemblyName);
            if (!Directory.Exists(directory))
            {
                return null;
            }

            var files = Directory.GetFiles(directory, "*.dll");
            if (files.Length == 0)
            {
                return null;
            }

            FileInfo matched = null;
            FileInfo newest = null;

            foreach (var path in files)
            {
                var file = new FileInfo(path);
                if (newest == null || file.LastWriteTime > newest.LastWriteTime)
                {
                    newest = file;
                }

                var identity = DllAssemblyMetadata.ReadIdentity(path);
                if (identity != null && string.Equals(identity.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    if (matched == null || file.LastWriteTime > matched.LastWriteTime)
                    {
                        matched = file;
                    }
                }
            }

            var latestFile = matched ?? newest;
            var fileHash = CalculateHash(latestFile.FullName);

            return new DllFileInfo
            {
                AssemblyName = assemblyName,
                FileHash = fileHash,
                FileSize = latestFile.Length,
                StoragePath = latestFile.FullName,
                UploadTime = latestFile.LastWriteTime
            };
        }

        /// <summary>
        /// 删除该程序集的指定版本。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希</param>
        /// <returns>删除前存在这个版本时为 true</returns>
        /// <remarks>
        /// 只删 <c>{hash}.dll</c> 这一个文件：同目录里的依赖与其它版本都不动。
        /// 程序集名是目录键，调用方负责先用 <c>AssemblyNames</c> 那类规则校验，同 <see cref="DeleteAsync"/>。
        /// 文件正被某个引擎进程加载时抛 <see cref="DllVersionInUseException"/>：那是调用方要如实转达的
        /// 状态（先停用那个版本），不是这里能重试掉的事。
        /// </remarks>
        /// <exception cref="DllVersionInUseException">文件被另一个进程占用，删不掉</exception>
        public Task<bool> DeleteVersionAsync(string assemblyName, string fileHash)
        {
            if (string.IsNullOrWhiteSpace(assemblyName) || string.IsNullOrWhiteSpace(fileHash))
            {
                return Task.FromResult(false);
            }

            var filePath = GetFilePath(assemblyName, fileHash);
            if (!File.Exists(filePath))
            {
                return Task.FromResult(false);
            }

            try
            {
                File.Delete(filePath);
            }
            catch (UnauthorizedAccessException ex)
            {
                // 单机模式下引擎用 Assembly.LoadFile 直接读存储里的这份文件，进程存活期间删不掉
                throw new DllVersionInUseException(assemblyName, fileHash, ex);
            }
            catch (IOException ex)
            {
                throw new DllVersionInUseException(assemblyName, fileHash, ex);
            }

            LoggerManager.LogSystem(LogLevel.Information,$"[System] SharedFolder Deleted {assemblyName}/{fileHash}");
            return Task.FromResult(true);
        }

        /// <summary>
        /// 版本保留：每个程序集只留最近 <paramref name="keep"/> 个版本。
        /// </summary>
        /// <param name="assemblyName">程序集名（目录键）</param>
        /// <param name="keep">保留的版本数；0 表示只留最新版本（以及被钉选的旧版本）</param>
        /// <param name="protectedHashes">必须保留的内容哈希（被任务钉选的版本）</param>
        /// <returns>实际删除的版本数</returns>
        /// <remarks>
        /// 只处理按 64 位十六进制命名的 <c>{hash}.dll</c>：同目录里的依赖（如 RanScheduler.Job.dll）
        /// 不按哈希命名，一律不动。按写入时刻倒序排列，最新一份永远保留（它就是"当前版本"）；
        /// 被任务钉选的旧版本即使超出 N 也保留。文件被引擎进程占用时记 warning 跳过，下一轮再试。
        /// </remarks>
        public Task<int> PruneVersionsAsync(string assemblyName, int keep, IReadOnlySet<string>? protectedHashes = null)
        {
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                return Task.FromResult(0);
            }

            var directory = Path.Combine(_basePath, assemblyName);
            if (!Directory.Exists(directory))
            {
                return Task.FromResult(0);
            }

            var versions = Directory.GetFiles(directory, "*.dll")
                .Select(path => new { Path = path, Hash = Path.GetFileNameWithoutExtension(path) })
                .Where(v => v.Hash.Length == 64 && v.Hash.All(Uri.IsHexDigit))
                .Select(v => new { v.Path, v.Hash, Written = new FileInfo(v.Path).LastWriteTimeUtc })
                .OrderByDescending(v => v.Written)
                .ToList();

            var deleted = 0;
            // 至少保留最新的一份：keep=0 也不该把当前版本删掉
            for (var i = Math.Max(keep, 1); i < versions.Count; i++)
            {
                var version = versions[i];
                if (protectedHashes != null && protectedHashes.Contains(version.Hash))
                {
                    continue;
                }

                try
                {
                    File.Delete(version.Path);
                    deleted++;
                    LoggerManager.LogSystem(LogLevel.Information,
                        $"[System] SharedFolder pruned {assemblyName}/{version.Hash}");
                }
                catch (Exception ex)
                {
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[System] SharedFolder failed to prune {assemblyName}/{version.Hash}: {ex.Message}");
                }
            }

            return Task.FromResult(deleted);
        }

        public Task DeleteAsync(string assemblyName)
        {
            var directory = Path.Combine(_basePath, assemblyName);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
                LoggerManager.LogSystem(LogLevel.Information,$"[System] SharedFolder Deleted {assemblyName}");
            }
            return Task.CompletedTask;
        }

        private string GetFilePath(string assemblyName, string fileHash)
        {
            // 按 assembly/hash 组织目录结构
            return Path.Combine(_basePath, assemblyName, $"{fileHash}.dll");
        }

        private string CalculateHash(string filePath)
        {
            using var sha256 = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            var hash = sha256.ComputeHash(stream);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }
}
