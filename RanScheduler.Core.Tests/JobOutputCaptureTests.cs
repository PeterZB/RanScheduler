using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using RanScheduler.Core.Job;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// DLL 插件的 Console 输出必须能归到当前 Job，而不是只留在进程 stdout。
    /// </summary>
    [Collection("StaticStateTests")]
    public class JobOutputCaptureTests
    {
        [Fact]
        public void CapturesConsoleOutAndError()
        {
            using var scope = JobOutputCapture.Begin(1001);

            Console.WriteLine("[job] step 1");
            Console.Error.WriteLine("[job] step 2 failed");

            scope.Output.Should().Contain("[job] step 1");
            scope.Error.Should().Contain("[job] step 2 failed");
        }

        [Fact]
        public async Task SeparatesConcurrentJobOutputs()
        {
            var tasks = Enumerable.Range(0, 6).Select(async i =>
            {
                using var scope = JobOutputCapture.Begin(2000 + i);
                await Task.Delay(10);
                Console.WriteLine($"job-{i}");
                return scope.Output.Trim();
            });

            var results = await Task.WhenAll(tasks);

            for (var i = 0; i < results.Length; i++)
            {
                results[i].Should().Be($"job-{i}");
            }
        }

        [Fact]
        public void RestoresOuterScopeWhenInnerScopeIsDisposed()
        {
            using var outer = JobOutputCapture.Begin(3001);
            Console.WriteLine("outer-1");

            var inner = JobOutputCapture.Begin(3002);
            Console.WriteLine("inner");
            inner.Output.Should().Contain("inner");
            inner.Dispose();

            Console.WriteLine("outer-2");
            outer.Output.Should().Contain("outer-1");
            outer.Output.Should().Contain("outer-2");
            outer.Output.Should().NotContain("inner");
        }
    }
}
