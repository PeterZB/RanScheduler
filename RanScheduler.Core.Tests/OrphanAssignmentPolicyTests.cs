using RanScheduler.Core.Cluster;
using RanScheduler.Core.Config;
using RanScheduler.Core.Db.Tables;
using System;
using System.Collections.Generic;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 孤儿台账判定：任务被删除后，它遗留的未完成分配行必须能被一次性挑出来批量收尾；
    /// 否则健康检查每轮都会重复处理，产生 "Job 已不存在" 的日志洪泛。
    /// </summary>
    public class OrphanAssignmentPolicyTests
    {
        private static JobAssignmentEntity Row(long jobId, AssignmentStatus status, long assignmentId = 1)
        {
            return new JobAssignmentEntity
            {
                AssignmentId = assignmentId,
                JobId = jobId,
                FiringTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                NodeId = "node-01",
                Status = (int)status,
                RetryCount = 0
            };
        }

        private static HashSet<long> Known(params long[] jobIds) => new HashSet<long>(jobIds);

        [Fact]
        public void SelectOrphans_ShouldSelectUnfinishedRowsOfDeletedJobs()
        {
            var rows = new List<JobAssignmentEntity>
            {
                Row(9001, AssignmentStatus.Assigned, 1),
                Row(9001, AssignmentStatus.Executing, 2),
                Row(9001, AssignmentStatus.Failed, 3)
            };

            var orphans = OrphanAssignmentPolicy.SelectOrphans(rows, Known());

            Assert.Equal(3, orphans.Count);
            Assert.All(orphans, row => Assert.Equal(9001, row.JobId));
        }

        [Fact]
        public void SelectOrphans_ShouldKeepRowsWhoseJobStillExists()
        {
            var rows = new List<JobAssignmentEntity>
            {
                Row(9001, AssignmentStatus.Assigned, 1),
                Row(179569580672050, AssignmentStatus.Executing, 2)
            };

            var orphans = OrphanAssignmentPolicy.SelectOrphans(rows, Known(9001, 179569580672050));

            Assert.Empty(orphans);
        }

        [Fact]
        public void SelectOrphans_ShouldOnlyReturnRowsOfMissingJobs()
        {
            var rows = new List<JobAssignmentEntity>
            {
                Row(9001, AssignmentStatus.Failed, 1),   // 已删
                Row(9002, AssignmentStatus.Failed, 2),   // 已删
                Row(179569580672050, AssignmentStatus.Executing, 3) // 仍在
            };

            var orphans = OrphanAssignmentPolicy.SelectOrphans(rows, Known(179569580672050));

            Assert.Equal(2, orphans.Count);
            Assert.DoesNotContain(orphans, row => row.JobId == 179569580672050);
            Assert.Contains(orphans, row => row.JobId == 9001);
            Assert.Contains(orphans, row => row.JobId == 9002);
        }

        [Fact]
        public void SelectOrphans_ShouldIgnoreCompletedRowsEvenForDeletedJobs()
        {
            // Completed 是历史记录（审计/台账），任务删除后不应再被改写
            var rows = new List<JobAssignmentEntity>
            {
                Row(9001, AssignmentStatus.Completed, 1),
                Row(9001, AssignmentStatus.Failed, 2)
            };

            var orphans = OrphanAssignmentPolicy.SelectOrphans(rows, Known());

            Assert.Single(orphans);
            Assert.Equal((int)AssignmentStatus.Failed, orphans[0].Status);
        }

        [Fact]
        public void SelectOrphans_ShouldReturnEmptyForNoRows()
        {
            Assert.Empty(OrphanAssignmentPolicy.SelectOrphans(
                Array.Empty<JobAssignmentEntity>(),
                Known(9001)));
        }
    }
}
