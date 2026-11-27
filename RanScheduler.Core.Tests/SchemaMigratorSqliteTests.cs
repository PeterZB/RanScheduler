using FluentAssertions;
using RanScheduler.Core.Db;
using RanScheduler.Core.Db.Migrations;
using SqlSugar;
using System;
using System.Linq;
using Xunit;

namespace RanScheduler.Core.Tests;

/// <summary>
/// 启动迁移：版本表只记一次、按版本升序执行、自定义迁移能真正落地，重复调用是幂等的。
/// </summary>
[Collection("StaticStateTests")]
public class SchemaMigratorSqliteTests : SqliteDatabaseTestBase
{
    [Fact]
    public void MigrationsAreRecordedOnceAndAddPerJobPolicyColumns()
    {
        using var db = DbFactory.GetClient();

        var first = SchemaMigrator.Migrate(db);
        var second = SchemaMigrator.Migrate(db);

        // 全部迁移按版本升序各执行一次；重复调用是幂等的
        first.Should().Equal(SchemaMigrator.Migrations.Select(m => m.Version));
        second.Should().BeEmpty();
        db.Queryable<SchemaMigrationEntity>().Count().Should().Be(SchemaMigrator.Migrations.Count);
        db.DbMaintenance.IsAnyTable("RanTimeJob", false).Should().BeTrue();

        // v2 必须真的把三列补进已有的任务表：老库跑起来 WebAPI 就不会再报 Unknown column
        db.DbMaintenance.GetColumnInfosByTableName("RanTimeJob", false)
            .Select(c => c.DbColumnName)
            .Should().Contain(new[] { "JobRetry", "JobTimeoutSeconds", "JobMisfirePolicy", "JobConcurrencyPolicy" });
    }

    [Fact]
    public void MigrateFromFactoryUsesTheGlobalConnection()
    {
        var applied = SchemaMigrator.MigrateFromFactory();

        applied.Should().Contain(1);
    }

    [Fact]
    public void CustomMigrationsApplyInOrderAndAreRecorded()
    {
        using var db = DbFactory.GetClient();
        var migrations = new[]
        {
            new SchemaMigration(1, "baseline-schema", _ => DbInit.InitTables()),
            new SchemaMigration(2, "add-demo-table", target => target.Ado.ExecuteCommand(
                "CREATE TABLE IF NOT EXISTS migrated_demo (id INTEGER PRIMARY KEY)")),
            new SchemaMigration(3, "noop", _ => { })
        };

        var first = SchemaMigrator.Migrate(db, migrations);
        var second = SchemaMigrator.Migrate(db, migrations);

        first.Should().Equal(1, 2, 3);
        second.Should().BeEmpty();
        db.DbMaintenance.IsAnyTable("migrated_demo", false).Should().BeTrue();
        db.Queryable<SchemaMigrationEntity>().OrderBy(x => x.Version).Select(x => x.Version).ToList()
            .Should().Equal(1L, 2L, 3L);
    }

    [Fact]
    public void ExistingDatabaseWithoutVersionTableGetsBaselineStamp()
    {
        using var db = DbFactory.GetClient();
        // 基类已经用 CodeFirst 建好表，模拟"升级前就存在、没有版本表"的库
        db.DbMaintenance.IsAnyTable(SchemaMigrator.TableName, false).Should().BeFalse();

        var applied = SchemaMigrator.Migrate(db);

        // 基线打戳之后，后续迁移（v2 补列）也要在这类老库上跑完
        applied.Should().Equal(SchemaMigrator.Migrations.Select(m => m.Version));
        db.Queryable<SchemaMigrationEntity>().Count().Should().Be(SchemaMigrator.Migrations.Count);
    }
}
