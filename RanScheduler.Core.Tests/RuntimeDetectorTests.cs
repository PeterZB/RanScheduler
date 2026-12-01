using System.Linq;
using FluentAssertions;
using RanScheduler.Core.Job;
using Xunit;

namespace RanScheduler.Core.Tests
{
    public class RuntimeDetectorTests
    {
        [Fact]
        public void DetectAll_ShouldReturnConfiguredRuntimeNames()
        {
            var runtimes = RuntimeDetector.DetectAll();

            runtimes.Select(r => r.Name).Should().Equal("python", "java", "go");

            // 当前 CI/开发机通常至少有 Python；没有时也不应抛异常，只是 Available=false。
            var python = runtimes.Single(r => r.Name == "python");
            python.Available.Should().BeTrue(python.Error);
            python.Version.Should().NotBeNullOrWhiteSpace();
        }
    }
}
