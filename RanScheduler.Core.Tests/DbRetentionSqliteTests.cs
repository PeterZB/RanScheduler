using FluentAssertions;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Tables;
using SqlSugar;
using System;
using Xunit;

namespace RanScheduler.Core.Tests;

/// <summary>
/// 保留策略：只删终态且超过保留期的台账行、超过保留期的日志行；分批循环要能把全部符合条件的行删完。
/// </summary>
[Collection("StaticStateTests")]
public class DbRetentionSqliteTests : SqliteDatabaseTestBase
{
    private static long AddAssignment(ISqlSugarClient db, int status, DateTime? completedAt)
    {
        return db.Insertable(new JobAssignmentEntity
        {
            JobId = 1,
            FiringTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            NodeId = "node-01",
            AssignedAt = DateTime.UtcNow.AddDays(-40),
            Status = status,
            CompletedAt = completedAt,
            Epoch = 1
        }).ExecuteReturnBigIdentity();
    }

    private static void EnsureLogTable(ISqlSugarClient db)
    {
        db.Ado.ExecuteCommand(
            "CREATE TABLE IF NOT EXISTS \"scheduler_logs\" (\"id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"timestamp\" DATETIME NOT NULL, \"message\" TEXT)");
    }

    [Fact]
    public void DeletesOnlyFinishedAssignmentsOlderThanCutoff()
    {
        using var db = DbFactory.GetClient();
        AddAssignment(db, 2, DateTime.UtcNow.AddDays(-40)); // 旧的成功
        AddAssignment(db, 3, DateTime.UtcNow.AddDays(-40)); // 旧的失败
        AddAssignment(db, 1, null);                        // 执行中：多旧都不能删
        AddAssignment(db, 2, DateTime.UtcNow.AddDays(-1));  // 最近的成功

        var deleted = DbRetention.CleanupAssignments(db, DateTime.UtcNow.AddDays(-30));

        deleted.Should().Be(2);
        db.Queryable<JobAssignmentEntity>().Count().Should().Be(2);
    }

    [Fact]
    public void BatchLoopDeletesEveryEligibleRow()
    {
        using var db = DbFactory.GetClient();
        for (var index = 0; index < 5; index++)
        {
            AddAssignment(db, 2, DateTime.UtcNow.AddDays(-40));
        }

        var deleted = DbRetention.CleanupAssignments(db, DateTime.UtcNow.AddDays(-30), batchSize: 2);

        deleted.Should().Be(5);
        db.Queryable<JobAssignmentEntity>().Count().Should().Be(0);
    }

    [Fact]
    public void DeletesOldLogsOnly()
    {
        using var db = DbFactory.GetClient();
        EnsureLogTable(db);
        db.Ado.ExecuteCommand(
            "INSERT INTO \"scheduler_logs\" (\"timestamp\", \"message\") VALUES (@timestamp, 'old')",
            new SugarParameter("@timestamp", DateTime.UtcNow.AddDays(-40)));
        db.Ado.ExecuteCommand(
            "INSERT INTO \"scheduler_logs\" (\"timestamp\", \"message\") VALUES (@timestamp, 'new')",
            new SugarParameter("@timestamp", DateTime.UtcNow));

        var deleted = DbRetention.CleanupLogs(db, DateTime.UtcNow.AddDays(-30));

        deleted.Should().Be(1);
        db.Ado.GetInt("SELECT COUNT(*) FROM \"scheduler_logs\"").Should().Be(1);
    }

    [Fact]
    public void MySqlDeleteUsesLimit()
    {
        var sql = DbRetention.BuildDeleteSql(DbType.MySql, "t", "id", "status < @cutoff");

        sql.Should().StartWith("DELETE FROM t,".Replace(",", " WHERE")).And.Contain("LIMIT @batch");
    }

    [Fact]
    public void SqliteDeleteUsesKeySubquery()
    {
        var sql = DbRetention.BuildDeleteSql(DbType.Sqlite, "t", "id", "status < @cutoff");

        sql.Should().StartWith("DELETE FROM t WHERE id IN (SELECT id FROM t WHERE").And.Contain("LIMIT @batch");
    }

    [Fact]
    public void SqlServerDeleteUsesTop()
    {
        var sql = DbRetention.BuildDeleteSql(DbType.SqlServer, "t", "id", "status < @cutoff");

        sql.Should().Contain("DELETE TOP (@batch) FROM t");
    }

    [Fact]
    public void MissingLogTableIsNotAnError()
    {
        using var db = DbFactory.GetClient();

        DbRetention.CleanupLogs(db, DateTime.UtcNow.AddDays(-1)).Should().Be(0);
    }
}
