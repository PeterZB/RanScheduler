using FluentAssertions;
using RanScheduler.Core.Cluster;
using RanScheduler.Core.Job;
using Xunit;

namespace RanScheduler.Core.Tests
{
    public class JobRuntimeEligibilityTests
    {
        [Theory]
        [InlineData("{\"runtime_python\":\"Python 3.14.8\"}", true)]
        [InlineData("{\"runtime_python\":\"\"}", false)]
        [InlineData("{}", true)]
        public void Python_requires_python_metric_when_present(string metrics, bool expected)
        {
            JobRuntimeEligibility.IsEligible(JobType.PythonScript, metrics).Should().Be(expected);
        }

        [Theory]
        [InlineData("{\"runtime_java\":\"openjdk version 17.0.10\"}", true)]
        [InlineData("{\"runtime_java\":\"\"}", false)]
        public void Java_requires_java_metric_when_present(string metrics, bool expected)
        {
            JobRuntimeEligibility.IsEligible(JobType.Java, metrics).Should().Be(expected);
        }

        [Fact]
        public void Non_external_jobs_do_not_require_runtime()
        {
            JobRuntimeEligibility.IsEligible(JobType.Http, "{}").Should().BeTrue();
            JobRuntimeEligibility.IsEligible(JobType.Dll, "{}").Should().BeTrue();
            JobRuntimeEligibility.IsEligible(JobType.Memory, "{}").Should().BeTrue();
        }

        [Fact]
        public void Go_binary_mode_counts_as_available()
        {
            JobRuntimeEligibility.IsEligible(JobType.Go, "{\"runtime_go\":\"binary mode\"}").Should().BeTrue();
            JobRuntimeEligibility.IsEligible(JobType.Go, "{\"runtime_go\":\"\"}").Should().BeFalse();
        }
    }
}
