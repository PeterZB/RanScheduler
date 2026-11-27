using FluentAssertions;
using RanScheduler.Core.Cluster.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 存储端版本保留：每个程序集只留最近 N 个版本，钉选的旧版本与依赖文件不动。
    /// </summary>
    public class DllStoragePruneTests : IDisposable
    {
        private const string AssemblyName = "Sample.Assembly";

        private readonly string _root;

        public DllStoragePruneTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "ranscheduler-dll-prune-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, AssemblyName));
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* 文件可能仍被占用 */ }
        }

        private string CreateVersion(string hash, int minutesAgo)
        {
            var path = Path.Combine(_root, AssemblyName, hash + ".dll");
            File.WriteAllText(path, "not a real assembly");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));
            return path;
        }

        [Fact]
        public async Task Prune_ShouldKeepNewestNAndPinned_AndLeaveDependencyFilesAlone()
        {
            var newest = CreateVersion(new string('a', 64), 1);
            var second = CreateVersion(new string('b', 64), 2);
            var pinned = new string('c', 64);
            var pinnedPath = CreateVersion(pinned, 3);
            var oldest = CreateVersion(new string('d', 64), 4);
            var dependency = Path.Combine(_root, AssemblyName, "RanScheduler.Job.dll");
            File.WriteAllText(dependency, "dependency");

            var store = new SharedFolderDllStore(_root);
            var protectedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pinned };

            var deleted = await store.PruneVersionsAsync(AssemblyName, keep: 2, protectedHashes);

            deleted.Should().Be(1);
            File.Exists(newest).Should().BeTrue("最新一份是当前版本，永远保留");
            File.Exists(second).Should().BeTrue("keep=2 保留最近两份");
            File.Exists(pinnedPath).Should().BeTrue("被任务钉选的旧版本必须保留");
            File.Exists(oldest).Should().BeFalse("超出版本数且未被钉选的应被裁剪");
            File.Exists(dependency).Should().BeTrue("不按哈希命名的依赖文件不参与裁剪");
        }

        [Fact]
        public async Task Prune_WithZeroKeep_ShouldLeaveOnlyTheNewestVersion()
        {
            var newest = CreateVersion(new string('a', 64), 1);
            var second = CreateVersion(new string('b', 64), 2);
            var third = CreateVersion(new string('c', 64), 3);

            var store = new SharedFolderDllStore(_root);

            var deleted = await store.PruneVersionsAsync(AssemblyName, keep: 0);

            deleted.Should().Be(2);
            File.Exists(newest).Should().BeTrue("当前版本不能被删");
            File.Exists(second).Should().BeFalse();
            File.Exists(third).Should().BeFalse();
        }
    }
}
