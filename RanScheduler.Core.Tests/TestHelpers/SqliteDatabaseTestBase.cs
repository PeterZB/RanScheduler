using System;
using System.IO;
using RanScheduler.Core.Db;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 面向真实数据库的测试基类：SqlSugarCore 自带 Microsoft.Data.Sqlite，
    /// 因此只走数据库的调度路径（台账回写、到期读取）不依赖外部 MySQL 就能回归。
    /// </summary>
    /// <remarks>
    /// 建表走 <c>DbInit.InitTables()</c>，与引擎启动引导的是同一套 DDL，
    /// 所以这些用例同时验证了 Sqlite 模式下引擎能真的完成建表引导。
    /// </remarks>
    public abstract class SqliteDatabaseTestBase : IDisposable
    {
        private readonly string _dbPath;
        private readonly string _previousConnectionString;
        private readonly string _previousDatabaseType;

        protected SqliteDatabaseTestBase()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), $"ranscheduler-test-{Guid.NewGuid():N}.db");
            _previousConnectionString = DbFactory.ConnectionString;
            _previousDatabaseType = DbFactory.DatabaseType;

            DbFactory.DatabaseType = "Sqlite";
            DbFactory.ConnectionString = $"Data Source={_dbPath}";
            DbInit.InitTables();
        }

        public virtual void Dispose()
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
    }
}
