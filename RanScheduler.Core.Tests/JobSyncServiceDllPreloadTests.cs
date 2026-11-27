using FluentAssertions;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Db;
using RanScheduler.Core.Job;
using RanScheduler.Core.Tests.TestHelpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// JobSyncService 的 Dll 预加载范围：只下载本节点可能执行的任务。
    /// </summary>
    [Collection("StaticStateTests")]
    public class JobSyncServiceDllPreloadTests : SqliteDatabaseTestBase
    {
        private readonly string _dllCachePath =
            Path.Combine(Path.GetTempPath(), $"ranscheduler-dllcache-{Guid.NewGuid():N}");

        public override void Dispose()
        {
            base.Dispose();

            try
            {
                Directory.Delete(_dllCachePath, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 预加载会真的把程序集载进进程，Windows 上进程存活期间那个文件删不掉：
                // 这里清不掉的缓存文件不影响断言结果，交给操作系统回收临时目录。
            }
        }

        [Fact]
        public async Task FullSync_ShouldPreloadOnlyJobsThisNodeMayExecute()
        {
            var db = DbFactory.GetClient();
            db.Insertable(NewDllJob(8_001, "AnyNodeDll", allowedNodes: null)).ExecuteCommand();
            db.Insertable(NewDllJob(8_002, "PinnedHereDll", allowedNodes: "node-01")).ExecuteCommand();
            db.Insertable(NewDllJob(8_003, "PinnedElsewhereDll", allowedNodes: "node-02")).ExecuteCommand();

            var store = new RecordingDllStore();
            var service = new JobSyncService(db, new DllFileManager(store, _dllCachePath), "node-01");

            await service.FullSyncAsync();

            store.InfoRequests.Should().NotContain("PinnedElsewhereDll");
            store.InfoRequests.Distinct().Should().BeEquivalentTo(new[] { "AnyNodeDll", "PinnedHereDll" });
        }

        [Fact]
        public async Task FullSync_ShouldStillCacheJobsThisNodeMayNotExecute()
        {
            var db = DbFactory.GetClient();
            db.Insertable(NewDllJob(8_011, "PinnedElsewhereDll", allowedNodes: "node-02")).ExecuteCommand();

            var service = new JobSyncService(db, new DllFileManager(new RecordingDllStore(), _dllCachePath), "node-01");

            await service.FullSyncAsync();

            // 跳过的是下载，不是任务本身：节点仍要知道这个任务存在
            service.GetJob(8_011).Should().NotBeNull();
            service.GetExecutableJobs().Should().BeEmpty();
        }

        private static TimeJob NewDllJob(long jobId, string assemblyName, string? allowedNodes)
        {
            return new TimeJob(jobId, $"Job{jobId}", "0 0 12 1 1 ?")
            {
                JobSourceType = JobType.Dll,
                JobAddress = assemblyName,
                AllowedNodes = allowedNodes,
            };
        }

        /// <summary>
        /// 记录取用次数的 Dll 存储：以测试程序集本身作为可加载的 Dll 负载，
        /// 这样预加载路径会真的走完"取信息 → 校验哈希 → 落地 → 加载"。
        /// </summary>
        private sealed class RecordingDllStore : IDllFileStore
        {
            private readonly byte[] _payload = File.ReadAllBytes(typeof(RecordingDllStore).Assembly.Location);
            private readonly string _hash;

            public RecordingDllStore()
            {
                _hash = Convert.ToHexString(SHA256.HashData(_payload)).ToLowerInvariant();
            }

            public List<string> InfoRequests { get; } = new();

            /// <summary>按版本取信息的次数（钉选版本时必须走这一条）。</summary>
            public List<string> VersionedInfoRequests { get; } = new();

            public Task<DllFileInfo> GetInfoAsync(string assemblyName)
            {
                InfoRequests.Add(assemblyName);
                return Task.FromResult(new DllFileInfo
                {
                    AssemblyName = assemblyName,
                    FileHash = _hash,
                    FileSize = _payload.Length,
                });
            }

            public Task<DllFileInfo> GetInfoAsync(string assemblyName, string fileHash)
            {
                VersionedInfoRequests.Add($"{assemblyName}/{fileHash}");
                return Task.FromResult(new DllFileInfo
                {
                    AssemblyName = assemblyName,
                    FileHash = fileHash,
                    FileSize = _payload.Length,
                });
            }

            public Task<bool> ExistsAsync(string assemblyName, string fileHash)
            {
                return Task.FromResult(true);
            }

            public Task<Stream> DownloadAsync(string assemblyName, string fileHash)
            {
                return Task.FromResult<Stream>(new MemoryStream(_payload));
            }

            public Task UploadAsync(string assemblyName, string fileHash, Stream fileStream)
            {
                throw new NotSupportedException();
            }

            public Task DeleteAsync(string assemblyName)
            {
                throw new NotSupportedException();
            }

            public Task<bool> DeleteVersionAsync(string assemblyName, string fileHash)
            {
                throw new NotSupportedException();
            }
        }
    }
}
