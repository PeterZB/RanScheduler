using FluentAssertions;
using RanScheduler.Core.Db;
using RanScheduler.Core.Job;
using SqlSugar;
using System;
using System.IO;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// DbFactory 的客户端生命周期与库类型映射约定。
    /// </summary>
    [Collection("StaticStateTests")]
    public class DbFactoryTests : IDisposable
    {
        private readonly string _dbPath;
        private readonly string _previousConnectionString;
        private readonly string _previousDatabaseType;

        public DbFactoryTests()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), $"ranscheduler-dbfactory-{Guid.NewGuid():N}.db");
            _previousConnectionString = DbFactory.ConnectionString;
            _previousDatabaseType = DbFactory.DatabaseType;

            DbFactory.DatabaseType = "Sqlite";
            DbFactory.ConnectionString = $"Data Source={_dbPath}";
        }

        public void Dispose()
        {
            DbFactory.ConnectionString = _previousConnectionString;
            DbFactory.DatabaseType = _previousDatabaseType;

            try
            {
                File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // 临时库文件删除失败不影响断言结果，交给操作系统回收
            }
        }

        [Fact]
        public void GetClient_ShouldNotShareOneClientAcrossCalls()
        {
            var first = DbFactory.GetClient();
            var second = DbFactory.GetClient();

            // 刻意的行为：引擎的调度循环、Worker 与 gRPC 管理面并发取用客户端，
            // 共享实例会在真机回归上打出 "Cannot Open when State is Connecting"，
            // 因此这里钉住"每次新建"。
            second.Should().NotBeSameAs(first);
        }

        [Fact]
        public void GetClient_ShouldReturnNullWithoutAConnectionString()
        {
            DbFactory.ConnectionString = string.Empty;

            DbFactory.GetClient().Should().BeNull();
        }

        [Theory]
        [InlineData("MySql", DbType.MySql)]
        [InlineData("mysql", DbType.MySql)]
        [InlineData("SqlServer", DbType.SqlServer)]
        [InlineData("sqlserver", DbType.SqlServer)]
        [InlineData("PostgreSQL", DbType.PostgreSQL)]
        [InlineData("postgresql", DbType.PostgreSQL)]
        [InlineData("Sqlite", DbType.Sqlite)]
        [InlineData("sqlite", DbType.Sqlite)]
        [InlineData("Oracle", DbType.Oracle)]
        [InlineData("oracle", DbType.Oracle)]
        public void GetConnectionConfig_ShouldMapDatabaseTypeIgnoringCase(string configured, DbType expected)
        {
            // 配置校验按大小写不敏感接受库类型；映射若大小写敏感，写成 "postgresql"
            // 会落到 default 被静默当成 MySQL 连
            DbFactory.GetConnectionConfig("Data Source=:memory:", configured).DbType.Should().Be(expected);
        }

        [Fact]
        public void GetConnectionConfig_ShouldCapMySqlConnectionTimeoutWhenMissing()
        {
            // 数据库不可达时，连接超时决定引擎卡多久：MySQL 默认 15 秒，期间 rs status 这类
            // 走库的 admin 调用全被拖住。没有显式配置时统一压到 5 秒。
            var capped = DbFactory.GetConnectionConfig("Server=localhost;Port=3306;Database=ran;Uid=root;Pwd=x;", "MySql");
            capped.ConnectionString.Should().Contain("Connection Timeout=5");

            // 显式配置的不覆盖（运维可能有意放宽）
            var explicitTimeout = DbFactory.GetConnectionConfig(
                "Server=localhost;Database=ran;Uid=root;Pwd=x;Connection Timeout=30;", "MySql");
            explicitTimeout.ConnectionString.Should().Contain("Connection Timeout=30");
            explicitTimeout.ConnectionString.Should().NotContain("Connection Timeout=5");

            // SQLite / 其他库不加 MySQL 专有参数
            DbFactory.GetConnectionConfig("Data Source=:memory:", "Sqlite")
                .ConnectionString.Should().NotContain("Connection Timeout");
        }

        [Fact]
        public void GetConnectionConfig_ShouldForceIntegerIdentityColumnsOnlyOnSqlite()
        {
            var property = typeof(TimeJob).GetProperty(nameof(TimeJob.keyId))!;

            var sqlite = DbFactory.GetConnectionConfig("Data Source=:memory:", "Sqlite");
            var sqliteColumn = new EntityColumnInfo { IsIdentity = true, DataType = "bigint" };
            sqlite.ConfigureExternalServices.EntityService(property, sqliteColumn);
            sqliteColumn.DataType.Should().Be("integer");

            // 其余库仍按实体声明生成 bigint，因此这条修复不需要迁移既有库
            var mySql = DbFactory.GetConnectionConfig("Server=localhost", "MySql");
            var mySqlColumn = new EntityColumnInfo { IsIdentity = true, DataType = "bigint" };
            mySql.ConfigureExternalServices.EntityService(property, mySqlColumn);
            mySqlColumn.DataType.Should().Be("bigint");
        }
    }
}
