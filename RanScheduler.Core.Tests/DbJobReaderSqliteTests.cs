using FluentAssertions;
using RanScheduler.Core.Db;
using RanScheduler.Core.Job;
using RanScheduler.Core.Tests.TestHelpers;
using RanScheduler.Core.Util;
using System;
using System.Linq;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// DbJobReader 的到期读取约定：只有"可运行且已到期"的行才会进入扫描集。
    /// </summary>
    [Collection("StaticStateTests")]
    public class DbJobReaderSqliteTests : SqliteDatabaseTestBase
    {
        private static void Persist(long jobId, int jobStatus)
        {
            var job = new TimeJob(jobId, $"Job{jobId}", "0 0 12 1 1 ?")
            {
                JobSourceType = JobType.Dll,
                JobStatus = jobStatus,
            };
            DbSync.AddJob(job).GetAwaiter().GetResult();

            // 构造一个已经到期的行：构造函数算出的下一次触发在明年 1 月 1 日
            var due = DateTimeOffset.UtcNow.GetMiliSeconds();
            DbFactory.GetClient().Updateable<TimeJob>()
                .SetColumns(x => new TimeJob { NextTriggerTime = due })
                .Where(x => x.JobId == jobId)
                .ExecuteCommand();
        }

        private static long[] ReadDueJobIds(long horizon)
        {
            return new DbJobReader()
                .ReadJobs(1000, horizon)
                .Select(j => j.JobId)
                .OrderBy(id => id)
                .ToArray();
        }

        [Fact]
        public void ReadJobs_ShouldReturnOnlySchedulableDueJobs()
        {
            Persist(9_101, jobStatus: 0); // 正常
            Persist(9_102, jobStatus: 1); // 暂停
            Persist(9_103, jobStatus: 2); // 弃用
            Persist(9_104, jobStatus: 3); // 只运行一次且已执行完：终态，取回来也没有分支会调度它

            ReadDueJobIds(DateTimeOffset.UtcNow.GetMiliSeconds() + 1000)
                .Should().Equal(9_101L);
        }

        [Fact]
        public void ReadJobs_ShouldExcludeJobsOutsideTheLookaheadWindow()
        {
            Persist(9_201, jobStatus: 0);

            ReadDueJobIds(DateTimeOffset.UtcNow.AddMinutes(-5).GetMiliSeconds())
                .Should().BeEmpty();
        }

        [Fact]
        public void ReadJobs_ShouldExcludeMemorySourceJobs()
        {
            var memoryJob = new TimeJob(9_301, "Job9301", "0 0 12 1 1 ?");
            memoryJob.NextTriggerTime = DateTimeOffset.UtcNow.GetMiliSeconds();
            DbFactory.GetClient().Insertable(memoryJob).ExecuteCommand();

            ReadDueJobIds(DateTimeOffset.UtcNow.GetMiliSeconds() + 1000)
                .Should().BeEmpty();
        }
    }
}
