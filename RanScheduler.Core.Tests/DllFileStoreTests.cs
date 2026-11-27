using FluentAssertions;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Core.Config;
using System.Security.Cryptography;

namespace RanScheduler.Core.Tests;

/// <summary>
/// DLL 存储的行为：取哪一份文件、上传下载的往返、以及配置错了要立刻报错。
/// </summary>
/// <remarks>
/// 这一层的失败以前是静默的：目录里"最新的一份"可能是依赖 DLL，
/// Minio 后端则是一组什么也不做的空方法。两条都让运维在别处看到症状。
/// </remarks>
[Collection("StaticStateTests")]
public class DllFileStoreTests : IDisposable
{
    private readonly string _root;

    public DllFileStoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"ranscheduler-dllstore-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响判定
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task GetInfo_prefers_the_file_whose_assembly_name_matches_the_directory()
    {
        // 目录里放两个不同的程序集：依赖的那个后写入（更"新"），但目录名指向另一个
        var assemblyName = "RanScheduler.Core";
        var directory = Path.Combine(_root, assemblyName);
        Directory.CreateDirectory(directory);

        var target = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, "aaaa1111.dll"));
        var dependency = CopyAssembly("RanScheduler.Job.dll", Path.Combine(directory, "bbbb2222.dll"));

        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(dependency, DateTime.UtcNow);

        var store = new SharedFolderDllStore(_root);

        var info = await store.GetInfoAsync(assemblyName);

        info.Should().NotBeNull();
        info!.FileHash.Should().Be(ComputeHash(target), "取的是与目录名同名的那个程序集，而不是最新写入的依赖");
        info.FileSize.Should().Be(new FileInfo(target).Length);
    }

    [Fact]
    public async Task GetInfo_falls_back_to_the_newest_file_when_nothing_matches_the_directory_name()
    {
        var directory = Path.Combine(_root, "Some.Assembly.That.Is.Not.Here");
        Directory.CreateDirectory(directory);

        var older = CopyAssembly("RanScheduler.Job.dll", Path.Combine(directory, "cccc3333.dll"));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-10));
        var newer = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, "dddd4444.dll"));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);

        var store = new SharedFolderDllStore(_root);

        var info = await store.GetInfoAsync("Some.Assembly.That.Is.Not.Here");

        info.Should().NotBeNull();
        info!.StoragePath.Should().Be(newer);
    }

    [Fact]
    public async Task GetInfo_returns_null_for_an_unknown_assembly()
    {
        var store = new SharedFolderDllStore(_root);

        (await store.GetInfoAsync("No.Such.Assembly")).Should().BeNull();
    }

    [Fact]
    public async Task GetInfo_for_a_pinned_version_returns_that_file()
    {
        var assemblyName = "RanScheduler.Core";
        var directory = Path.Combine(_root, assemblyName);
        Directory.CreateDirectory(directory);

        // 存储里的文件名就是内容哈希（上传与 build.ps1 都按这个规则写），
        // 因此这里用两个哈希名代表同一程序集的两个版本
        var olderHash = new string('a', 64);
        var newerHash = new string('b', 64);
        var older = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{olderHash}.dll"));
        var newer = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{newerHash}.dll"));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);

        var store = new SharedFolderDllStore(_root);

        var pinned = await store.GetInfoAsync(assemblyName, olderHash);
        pinned.Should().NotBeNull();
        pinned!.StoragePath.Should().Be(older, "钉选版本取的是那一个文件，而不是当前版本");
        pinned.FileHash.Should().Be(olderHash);

        (await store.GetInfoAsync(assemblyName, new string('c', 64))).Should().BeNull("存储里没有这个版本");
    }

    [Fact]
    public async Task ListVersions_lists_only_this_assembly_newest_first()
    {
        var assemblyName = "RanScheduler.Core";
        var directory = Path.Combine(_root, assemblyName);
        Directory.CreateDirectory(directory);

        var olderHash = new string('a', 64);
        var newerHash = new string('b', 64);
        var older = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{olderHash}.dll"));
        var newer = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{newerHash}.dll"));
        // 同目录里的依赖不属于这个程序集，不该出现在版本清单里
        CopyAssembly("RanScheduler.Job.dll", Path.Combine(directory, "RanScheduler.Job.dll"));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);

        var store = new SharedFolderDllStore(_root);

        var versions = await store.ListVersionsAsync(assemblyName);

        versions.Should().HaveCount(2, "只列属于该程序集的文件");
        versions[0].FileHash.Should().Be(newerHash, "最新写入的版本排在前面");
        versions[1].FileHash.Should().Be(olderHash);
        (await store.ListVersionsAsync("No.Such.Assembly")).Should().BeEmpty();
    }

    [Fact]
    public async Task Upload_then_download_round_trips_and_names_the_file_after_its_hash()
    {
        var store = new SharedFolderDllStore(_root);
        var content = new byte[4096];
        Random.Shared.NextBytes(content);
        var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

        using (var source = new MemoryStream(content))
        {
            await store.UploadAsync("Demo.Assembly", hash, source);
        }

        File.Exists(Path.Combine(_root, "Demo.Assembly", $"{hash}.dll")).Should().BeTrue();
        (await store.ExistsAsync("Demo.Assembly", hash)).Should().BeTrue();
        (await store.ExistsAsync("Demo.Assembly", new string('0', 64))).Should().BeFalse();

        using var downloaded = await store.DownloadAsync("Demo.Assembly", hash);
        using var buffer = new MemoryStream();
        await downloaded.CopyToAsync(buffer);
        buffer.ToArray().Should().Equal(content);

        (await store.GetInfoAsync("Demo.Assembly"))!.FileHash.Should().Be(hash);
    }

    [Fact]
    public async Task Delete_removes_every_version_of_the_assembly()
    {
        var store = new SharedFolderDllStore(_root);
        var directory = Path.Combine(_root, "Demo.Assembly");
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, "v1.dll"), new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(Path.Combine(directory, "v2.dll"), new byte[] { 4, 5, 6 });

        await store.DeleteAsync("Demo.Assembly");

        Directory.Exists(directory).Should().BeFalse();
        (await store.GetInfoAsync("Demo.Assembly")).Should().BeNull();
    }

    [Fact]
    public async Task DeleteVersion_removes_only_that_version()
    {
        var assemblyName = "RanScheduler.Core";
        var directory = Path.Combine(_root, assemblyName);
        Directory.CreateDirectory(directory);

        var olderHash = new string('a', 64);
        var newerHash = new string('b', 64);
        var older = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{olderHash}.dll"));
        var newer = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{newerHash}.dll"));
        // 同目录里的依赖不属于这个程序集，删版本不该碰它
        var dependency = CopyAssembly("RanScheduler.Job.dll", Path.Combine(directory, "RanScheduler.Job.dll"));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddMinutes(-10));

        var store = new SharedFolderDllStore(_root);

        (await store.DeleteVersionAsync(assemblyName, olderHash)).Should().BeTrue();
        File.Exists(older).Should().BeFalse("删掉的正是那个版本");
        File.Exists(newer).Should().BeTrue("其它版本不受影响");
        File.Exists(dependency).Should().BeTrue("依赖文件不属于这个程序集的版本");
        (await store.GetInfoAsync(assemblyName, olderHash)).Should().BeNull();
        (await store.GetInfoAsync(assemblyName, newerHash)).Should().NotBeNull();
    }

    [Fact]
    public async Task DeleteVersion_reports_a_version_that_is_not_there()
    {
        var assemblyName = "RanScheduler.Core";
        var directory = Path.Combine(_root, assemblyName);
        Directory.CreateDirectory(directory);
        var hash = new string('a', 64);
        var file = CopyAssembly("RanScheduler.Core.dll", Path.Combine(directory, $"{hash}.dll"));

        var store = new SharedFolderDllStore(_root);

        (await store.DeleteVersionAsync(assemblyName, new string('c', 64)))
            .Should().BeFalse("存储里没有这个版本，删不掉");
        (await store.DeleteVersionAsync("No.Such.Assembly", hash)).Should().BeFalse();
        File.Exists(file).Should().BeTrue();
        Directory.Exists(directory).Should().BeTrue("删版本不删目录");
    }

    [Fact]
    public void Factory_rejects_minio_instead_of_returning_a_do_nothing_store()
    {
        var config = new DllStorageConfig
        {
            Type = "Minio",
            Config = new Dictionary<string, string>
            {
                ["endpoint"] = "localhost:9000",
                ["accessKey"] = "minioadmin",
                ["secretKey"] = "minioadmin",
                ["bucket"] = "ran-dlls"
            }
        };

        Action create = () => DllFileStoreFactory.Create(config);

        create.Should().Throw<NotSupportedException>().WithMessage("*MinIO*");
    }

    [Fact]
    public void Factory_rejects_http_because_the_engine_never_serves_from_it()
    {
        var config = new DllStorageConfig
        {
            Type = "Http",
            Config = new Dictionary<string, string> { ["baseUrl"] = "http://dlls:8080/api/dlls" }
        };

        Action create = () => DllFileStoreFactory.Create(config);

        create.Should().Throw<NotSupportedException>().WithMessage("*gRPC*");
    }

    [Fact]
    public void Factory_rejects_an_unknown_type_and_a_missing_path()
    {
        Action unknownType = () => DllFileStoreFactory.Create(new DllStorageConfig { Type = "S3" });
        Action missingPath = () => DllFileStoreFactory.Create(new DllStorageConfig { Type = "SharedFolder" });

        unknownType.Should().Throw<NotSupportedException>();
        missingPath.Should().Throw<ArgumentException>().WithMessage("*path*");
    }

    [Fact]
    public void Factory_builds_a_shared_folder_store_from_the_same_config_shape_as_the_engine()
    {
        var config = new DllStorageConfig
        {
            Type = "SharedFolder",
            Config = new Dictionary<string, string> { ["path"] = _root }
        };

        var store = DllFileStoreFactory.Create(config);

        store.Should().BeOfType<SharedFolderDllStore>();
    }

    /// <summary>
    /// 把测试输出目录里的真实程序集复制到存储目录，用来验证"按程序集名挑文件"。
    /// </summary>
    private static string CopyAssembly(string fileName, string targetPath)
    {
        var source = Path.Combine(AppContext.BaseDirectory, fileName);
        File.Exists(source).Should().BeTrue($"{fileName} 应当随测试一起输出");
        File.Copy(source, targetPath, overwrite: true);
        return targetPath;
    }

    private static string ComputeHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
