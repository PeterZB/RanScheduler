using FluentAssertions;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using RanScheduler.Core.Job;
using RanScheduler.Core.Tests.TestHelpers;
using System;
using System.Linq;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// Sqlite 模式下的建表引导：配置校验与文档都宣称支持 Sqlite，
    /// 因此 <c>DbInit.InitTables()</c> 必须真的建出全量表结构与两个唯一索引。
    /// </summary>
    [Collection("StaticStateTests")]
    public class DbInitSqliteTests : SqliteDatabaseTestBase
    {
        private static readonly string[] EngineTables =
        {
            "RanTimeJob",
            "RunningLog",
            "http_job_configs",
            "http_job_auths",
            "cluster_nodes",
            "cluster_leader_lock",
            "job_assignments",
        };

        [Fact]
        public void InitTables_ShouldCreateEveryEngineTable()
        {
            var db = DbFactory.GetClient();

            foreach (var table in EngineTables)
            {
                db.DbMaintenance.IsAnyTable(table, false).Should().BeTrue($"DbInit 应建出 {table}");
            }
        }

        [Fact]
        public void InitTables_ShouldCreateBothUniqueIndexes()
        {
            var db = DbFactory.GetClient();

            db.DbMaintenance.IsAnyIndex("uk_rantimejob_jobid").Should().BeTrue();
            db.DbMaintenance.IsAnyIndex("uk_job_firing").Should().BeTrue();
        }

        [Fact]
        public void JobIdUniqueIndex_ShouldRejectADuplicateJobId()
        {
            var db = DbFactory.GetClient();
            db.Insertable(NewJob(7_001, "Job7001")).ExecuteCommand();

            var duplicate = NewJob(7_001, "Job7001-again");
            var insertDuplicate = () => db.Insertable(duplicate).ExecuteCommand();

            insertDuplicate.Should().Throw<Exception>();
        }

        [Fact]
        public void FiringUniqueIndex_ShouldRejectADuplicateFiring()
        {
            var db = DbFactory.GetClient();
            db.Insertable(NewAssignment(7_002, 111)).ExecuteCommand();

            var duplicate = NewAssignment(7_002, 111);
            var insertDuplicate = () => db.Insertable(duplicate).ExecuteCommand();

            // 同一 occurrence 重复派单必须退化为插入失败，而不是产生第二行台账
            insertDuplicate.Should().Throw<Exception>();
        }

        [Fact]
        public void AssignmentIdentityColumn_ShouldAssignIds()
        {
            var db = DbFactory.GetClient();
            db.Insertable(NewAssignment(7_003, 111)).ExecuteCommand();
            db.Insertable(NewAssignment(7_003, 222)).ExecuteCommand();

            var rows = db.Queryable<JobAssignmentEntity>().Where(x => x.JobId == 7_003).ToList();

            rows.Should().HaveCount(2);
            rows.Select(row => row.AssignmentId).Should().OnlyHaveUniqueItems();
            rows.Should().OnlyContain(row => row.AssignmentId > 0);
        }

        [Fact]
        public void HttpJobConfig_ShouldAcceptOmittedOptionalColumns()
        {
            var db = DbFactory.GetClient();
            var config = new HttpJobConfigEntity
            {
                JobId = 7_004,
                Url = "http://localhost:8080/probe",
                Method = "POST",
                Headers = null,
                BodyTemplate = null,
            };
            db.Insertable(config).ExecuteCommand();

            var reloaded = db.Queryable<HttpJobConfigEntity>().Where(x => x.JobId == 7_004).First();

            reloaded.Url.Should().Be("http://localhost:8080/probe");
            reloaded.Headers.Should().BeNull();
            reloaded.BodyTemplate.Should().BeNull();
        }

        private static TimeJob NewJob(long jobId, string name)
        {
            return new TimeJob(jobId, name, "0 0 12 1 1 ?") { JobSourceType = JobType.Dll };
        }

        private static JobAssignmentEntity NewAssignment(long jobId, long firingTime)
        {
            return new JobAssignmentEntity
            {
                JobId = jobId,
                FiringTime = firingTime,
                NodeId = "node-01",
                AssignedAt = DateTime.UtcNow,
            };
        }
    }
}
