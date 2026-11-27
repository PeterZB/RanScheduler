using FluentAssertions;
using RanScheduler.Core.Engine;
using RanScheduler.Core.Job;
using RanScheduler.Core.RanTask;
using RanScheduler.Job;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests;

/// <summary>
/// Admin 状态的 RunningJobs 来自 JobExecutorDispatcher 的在途计数：
/// 执行期间应为 1，结束后回到 0。
/// </summary>
[Collection("StaticStateTests")]
public class JobExecutorDispatcherRunningTests
{
    [Fact]
    public async Task RunningJobsReflectsInFlightExecution()
    {
        const long jobId = 918_273_645L;
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var job = new TimeJob(jobId, "slow-job", "0 0 0 1 1 ?", _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return new JobExecuteResult { IsSuccess = true, ExecuteLog = "done", ExecuteResult = "done" };
        });

        EngineContext.AddJob(job);
        using var supervisor = new TaskSupervisor();
        var dispatcher = new JobExecutorDispatcher();

        try
        {
            var run = dispatcher.ExecuteAsync(jobId, supervisor, null, null, "test");

            started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
            JobExecutorDispatcher.RunningJobs.Should().Be(1);

            release.Set();
            await run;

            JobExecutorDispatcher.RunningJobs.Should().Be(0);
        }
        finally
        {
            release.Set();
            EngineContext.RemoveJob(jobId);
        }
    }
}
