using FluentAssertions;
using Moq;
using RanScheduler.Core.Cluster.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 本地 DLL 缓存回收：只删"超期且没有被钉选"的版本。
    /// </summary>
    public class DllCacheCleanupTests : IDisposable
    {
        private const string AssemblyName = "Sample.Assembly";

        private readonly string _root;

        public DllCacheCleanupTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "ranscheduler-dll-cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, AssemblyName));
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* 文件可能仍被占用 */ }
        }

        private string CreateVersion(string hash, DateTime lastAccess)
        {
            var path = Path.Combine(_root, AssemblyName, hash + ".dll");
            File.WriteAllText(path, "not a real assembly");
            File.SetLastAccessTime(path, lastAccess);
            return path;
        }

        [Fact]
        public async Task Cleanup_ShouldDeleteOldUnprotectedVersion_ButKeepPinnedAndFreshOnes()
        {
            var old = DateTime.Now.AddDays(-30);
            var pinned = new string('a', 64);
            var stale = new string('b', 64);
            var fresh = new string('c', 64);

            var pinnedPath = CreateVersion(pinned, old);
            var stalePath = CreateVersion(stale, old);
            var freshPath = CreateVersion(fresh, DateTime.Now);

            var manager = new DllFileManager(Mock.Of<IDllFileStore>(), _root);
            var protectedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pinned };

            var deleted = await manager.CleanupCacheAsync(TimeSpan.FromDays(7), protectedHashes);

            deleted.Should().Be(1);
            File.Exists(pinnedPath).Should().BeTrue("钉选的版本必须保留");
            File.Exists(freshPath).Should().BeTrue("未超期的版本不该被删");
            File.Exists(stalePath).Should().BeFalse("超期且未钉选的版本应被回收");
        }

        [Fact]
        public async Task Cleanup_WithoutProtection_ShouldDeleteEveryOldVersion()
        {
            var old = DateTime.Now.AddDays(-30);
            var first = CreateVersion(new string('a', 64), old);
            var second = CreateVersion(new string('b', 64), old);

            var manager = new DllFileManager(Mock.Of<IDllFileStore>(), _root);

            var deleted = await manager.CleanupCacheAsync(TimeSpan.FromDays(7));

            deleted.Should().Be(2);
            File.Exists(first).Should().BeFalse();
            File.Exists(second).Should().BeFalse();
        }
    }
}
