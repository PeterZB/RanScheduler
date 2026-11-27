using FluentAssertions;
using RanScheduler.Core.Cluster.Storage;
using RanScheduler.Job;

namespace RanScheduler.Core.Tests;

/// <summary>
/// 程序集元数据读取：认得出身份，只把符合入口签名的方法当作任务入口。
/// </summary>
/// <remarks>
/// 读的是磁盘上的文件而不是已加载的程序集，所以这里用测试程序集自己当样本：
/// 它随测试一起输出，且其中的 <see cref="JobEntryFixture"/> 就是一份真实的入口样本。
/// </remarks>
public class DllAssemblyMetadataTests
{
    private static string TestAssemblyPath => typeof(DllAssemblyMetadataTests).Assembly.Location;

    [Fact]
    public void ReadIdentity_reports_the_name_and_version_of_a_managed_assembly()
    {
        var identity = DllAssemblyMetadata.ReadIdentity(TestAssemblyPath);

        identity.Should().NotBeNull();
        identity!.Name.Should().Be("RanScheduler.Core.Tests");
        identity.Version.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void ReadIdentity_returns_null_for_a_file_that_is_not_a_managed_assembly()
    {
        var path = WriteTempFile("not-an-assembly.dll", new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03 });

        DllAssemblyMetadata.ReadIdentity(path).Should().BeNull();
    }

    [Fact]
    public void ReadIdentity_returns_null_for_an_empty_file()
    {
        var path = WriteTempFile("empty.dll", Array.Empty<byte>());

        DllAssemblyMetadata.ReadIdentity(path).Should().BeNull();
    }

    [Fact]
    public void ReadJobEntries_finds_the_methods_matching_the_engine_entry_signature()
    {
        var entries = DllAssemblyMetadata.ReadJobEntries(TestAssemblyPath);

        var fixture = entries.Where(entry => entry.TypeName == typeof(JobEntryFixture).FullName).ToList();
        fixture.Should().ContainSingle();
        fixture[0].MethodName.Should().Be(nameof(JobEntryFixture.ExecuteJob));
    }

    [Fact]
    public void ReadJobEntries_skips_methods_that_do_not_match_the_signature()
    {
        var entries = DllAssemblyMetadata.ReadJobEntries(TestAssemblyPath);
        var names = entries.Select(entry => entry.MethodName).ToList();

        // 多一个参数、参数类型不对、返回类型不对、非公开方法：都不是入口
        names.Should().NotContain(nameof(JobEntryFixture.ExecuteWithExtraArgument));
        names.Should().NotContain(nameof(JobEntryFixture.ExecuteOnTheWrongParameterType));
        names.Should().NotContain(nameof(JobEntryFixture.ExecuteWithTheWrongReturnType));
        names.Should().NotContain("ExecutePrivately");
    }

    [Fact]
    public void ReadJobEntries_skips_public_methods_of_non_public_types()
    {
        var entries = DllAssemblyMetadata.ReadJobEntries(TestAssemblyPath);

        entries.Should().NotContain(entry => entry.TypeName == typeof(InternalJobEntryFixture).FullName);
    }

    [Fact]
    public void ReadJobEntries_returns_empty_for_a_file_that_is_not_a_managed_assembly()
    {
        var path = WriteTempFile("garbage.dll", new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 });

        DllAssemblyMetadata.ReadJobEntries(path).Should().BeEmpty();
    }

    /// <summary>
    /// 写一个临时文件；测试结束时随进程退出留在临时目录，不影响判定。
    /// </summary>
    private static string WriteTempFile(string fileName, byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ranscheduler-meta-{Guid.NewGuid():N}-{fileName}");
        File.WriteAllBytes(path, content);
        return path;
    }
}

/// <summary>
/// 入口签名的样本：只有 <see cref="ExecuteJob"/> 符合 <c>JobExecuteResult M(IJobExecuteContext)</c>。
/// </summary>
public class JobEntryFixture
{
    public JobExecuteResult ExecuteJob(IJobExecuteContext context) => new() { IsSuccess = true };

    public JobExecuteResult ExecuteWithExtraArgument(IJobExecuteContext context, int retry) => new();

    public JobExecuteResult ExecuteOnTheWrongParameterType(string context) => new();

    public string ExecuteWithTheWrongReturnType(IJobExecuteContext context) => string.Empty;

    private JobExecuteResult ExecutePrivately(IJobExecuteContext context) => new();
}

/// <summary>
/// 非公开类型：类型本身不可见，其中的方法即使签名正确也不是入口。
/// </summary>
internal class InternalJobEntryFixture
{
    public JobExecuteResult ExecuteJob(IJobExecuteContext context) => new();
}
