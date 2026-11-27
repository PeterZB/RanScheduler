using System;

namespace RanScheduler.Core.Cluster.Storage
{
    /// <summary>
    /// 要删除的程序集版本正被某个引擎进程加载，文件删不掉。
    /// </summary>
    /// <remarks>
    /// Windows 上已加载的程序集文件在进程存活期间被占用。单机模式（没有 <c>dll_storage</c>）下引擎
    /// 用 <c>AssemblyJobExecutor</c> 直接读存储里的那份文件，因此这条不是异常输入，而是一个要如实
    /// 报告的状态：等到没有进程再用这个版本（重启那个节点）再删。
    /// </remarks>
    public class DllVersionInUseException : Exception
    {
        /// <summary>程序集名。</summary>
        public string AssemblyName { get; }

        /// <summary>内容哈希（版本）。</summary>
        public string FileHash { get; }

        /// <summary>
        /// 创建异常。
        /// </summary>
        /// <param name="assemblyName">程序集名</param>
        /// <param name="fileHash">内容哈希</param>
        /// <param name="innerException">底层文件系统异常</param>
        public DllVersionInUseException(string assemblyName, string fileHash, Exception innerException)
            : base(
                $"Version {fileHash} of assembly '{assemblyName}' is in use by a running engine process, " +
                "so it cannot be deleted now; stop the node that loaded it and retry.",
                innerException)
        {
            AssemblyName = assemblyName;
            FileHash = fileHash;
        }
    }
}
