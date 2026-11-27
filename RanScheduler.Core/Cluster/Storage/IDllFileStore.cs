using System;
using System.IO;
using System.Threading.Tasks;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// Dll 文件信息
    /// </summary>
    public class DllFileInfo
    {
        public string AssemblyName { get; set; }
        public string FileHash { get; set; }  // SHA256
        public long FileSize { get; set; }
        public string StoragePath { get; set; }
        public DateTime UploadTime { get; set; }
    }

    /// <summary>
    /// Dll 文件存储接口
    /// </summary>
    public interface IDllFileStore
    {
        /// <summary>
        /// 上传 Dll 文件
        /// </summary>
        Task UploadAsync(string assemblyName, string fileHash, Stream fileStream);

        /// <summary>
        /// 下载 Dll 文件
        /// </summary>
        Task<Stream> DownloadAsync(string assemblyName, string fileHash);

        /// <summary>
        /// 检查文件是否存在
        /// </summary>
        Task<bool> ExistsAsync(string assemblyName, string fileHash);

        /// <summary>
        /// 获取文件元数据
        /// </summary>
        Task<DllFileInfo> GetInfoAsync(string assemblyName);

        /// <summary>
        /// 获取指定版本的元数据。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希（存储里的文件名就是它）</param>
        /// <returns>该版本的元数据；存储里没有这个版本时为 null</returns>
        /// <remarks>
        /// 任务可以钉选版本：钉选后引擎按这个哈希取文件，而不是取"当前版本"。
        /// </remarks>
        Task<DllFileInfo> GetInfoAsync(string assemblyName, string fileHash);

        /// <summary>
        /// 删除某个程序集的指定版本（只删这一个文件）。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希（存储里的文件名就是它）</param>
        /// <returns>删除前存在这个版本时为 true</returns>
        /// <remarks>
        /// 存储只增不删会让每个改过的版本永久留着：无用的版本只能靠运维手工清理，而删错版本
        /// （删掉还有任务钉着的那一个）要到任务执行时才以"存储里没有这个版本"暴露。
        /// 存在性检查因此是调用方的责任，这一层只如实报告删掉了什么。
        /// </remarks>
        /// <exception cref="DllVersionInUseException">文件正被某个引擎进程加载，删不掉</exception>
        Task<bool> DeleteVersionAsync(string assemblyName, string fileHash);

        /// <summary>
        /// 删除程序集及其全部版本。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        Task DeleteAsync(string assemblyName);
    }
}
