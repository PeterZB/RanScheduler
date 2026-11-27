using FluentAssertions;
using RanScheduler.Core.Db;
using RanScheduler.Core.Job;
using RanScheduler.Core.Tests.TestHelpers;
using RanScheduler.Core.Util;
using System;
using System.Threading.Tasks;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// DbSync 的写库约定：调度推进只回写调度字段，且必须让集群增量同步看得到。
    /// </summary>
    [Collection("StaticStateTests")]
    public class DbSyncSqliteTests : SqliteDatabaseTestBase
    {
        private static TimeJob NewPersistedJob(long jobId)
        {
            var job = new TimeJob(jobId, $"Job{jobId}", "0 0 12 1 1 ?")
            {
                JobSourceType = JobType.Dll,
            };
            DbSync.AddJob(job).GetAwaiter().GetResult();
            return job;
        }

        private static TimeJob Reload(long jobId)
        {
            return DbFactory.GetClient().Queryable<TimeJob>().Where(x => x.JobId == jobId).First();
        }

        [Fact]
        public async Task UpdateJobSync_ShouldPersistUpdatedAt()
        {
            var job = NewPersistedJob(9_001);
            var syncWatermark = Reload(9_001).UpdatedAt;

            // 调度推进一次，UpdatedAt 是集群增量同步（UpdatedAt > _lastSyncTime）唯一的时间依据
            job.NextTriggerTime = DateTimeOffset.UtcNow.AddHours(3).GetMiliSeconds();
            job.RefreshNext(DateTimeOffset.UtcNow);

            DbSync.UpdateJobSync(new[] { job });

            var reloaded = Reload(9_001);
            reloaded.NextTriggerTime.Should().Be(job.NextTriggerTime);
            reloaded.UpdatedAt.Should().BeAfter(syncWatermark);
            reloaded.UpdatedAt.Should().BeCloseTo(job.UpdatedAt, TimeSpan.FromSeconds(1));
        }

        [Fact]
        public async Task UpdateJobSync_ShouldNotOverwriteConcurrentEdits()
        {
            var job = NewPersistedJob(9_002);
            var stale = Reload(9_002);

            // 模拟 WebAPI 在两次扫描之间暂停任务并改了 cron
            var editDb = DbFactory.GetClient();
            editDb.Updateable<TimeJob>()
                .SetColumns(x => new TimeJob { JobStatus = 1, JobCron = "0 30 8 * * ?" })
                .Where(x => x.JobId == 9_002)
                .ExecuteCommand();

            stale.RefreshNext(DateTimeOffset.UtcNow);
            DbSync.UpdateJobSync(new[] { stale });

            var reloaded = Reload(9_002);
            reloaded.NextTriggerTime.Should().Be(stale.NextTriggerTime);
            reloaded.JobStatus.Should().Be(1);
            reloaded.JobCron.Should().Be("0 30 8 * * ?");
        }

        [Fact]
        public async Task RemoveJob_ShouldDeleteByJobIdNotByPrimaryKey()
        {
            NewPersistedJob(9_003);
            NewPersistedJob(9_004);

            await DbSync.RemoveJob(9_004);

            var db = DbFactory.GetClient();
            db.Queryable<TimeJob>().Any(x => x.JobId == 9_004).Should().BeFalse();
            db.Queryable<TimeJob>().Any(x => x.JobId == 9_003).Should().BeTrue();
        }
    }
}
