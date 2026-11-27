using SqlSugar;
using System;
using System.Collections.Generic;

namespace RanScheduler.Core.Db
{
    /// <summary>
    /// 历史数据的保留策略：删除超过保留期的终态台账行与日志行。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 只删"已经结束"的行：<c>job_assignments</c> 的 status 2（Completed）/ 3（Failed）且
    /// <c>completed_at</c> 早于保留期；Pending / Executing 无论多旧都不动——那些行还在被
    /// 认领与回收逻辑使用。
    /// </para>
    /// <para>
    /// 分批删除：MySQL 用 <c>DELETE ... LIMIT</c>，SQLite 用主键子查询 + LIMIT，
    /// SQL Server 用 <c>DELETE TOP</c>；其它库退化为一次删完。
    /// </para>
    /// </remarks>
    public static class DbRetention
    {
        /// <summary>Serilog MySQL sink 的默认表名。</summary>
        public const string LogTableName = "scheduler_logs";

        /// <summary>删除终态的、超过保留期的台账行，返回删除行数。</summary>
        public static int CleanupAssignments(ISqlSugarClient db, DateTime cutoffUtc, int batchSize = 1000)
        {
            var status = Quote(db, "status");
            var completedAt = Quote(db, "completed_at");
            return Cleanup(
                db,
                "job_assignments",
                "assignment_id",
                $"{status} IN (2, 3) AND {completedAt} IS NOT NULL AND {completedAt} < @cutoff",
                cutoffUtc,
                batchSize);
        }

        /// <summary>删除超过保留期的 scheduler_logs 行，返回删除行数。</summary>
        public static int CleanupLogs(ISqlSugarClient db, DateTime cutoffUtc, int batchSize = 1000)
        {
            return Cleanup(
                db,
                LogTableName,
                "id",
                $"{Quote(db, "timestamp")} < @cutoff",
                cutoffUtc,
                batchSize);
        }

        private static int Cleanup(
            ISqlSugarClient db,
            string table,
            string keyColumn,
            string predicate,
            DateTime cutoffUtc,
            int batchSize)
        {
            batchSize = Math.Clamp(batchSize, 1, 10_000);

            // 表还没建（例如日志 sink 尚未初始化）时视为 0 行，不把清理循环打挂
            if (!TableExists(db, table))
            {
                return 0;
            }

            var dbType = db.CurrentConnectionConfig.DbType;
            var tableSql = Quote(db, table);
            var keySql = Quote(db, keyColumn);
            var batched = dbType == DbType.MySql || dbType == DbType.Sqlite || dbType == DbType.SqlServer;
            var sql = BuildDeleteSql(dbType, tableSql, keySql, predicate);

            var total = 0;
            while (true)
            {
                var parameters = new List<SugarParameter> { new("@cutoff", cutoffUtc) };
                if (batched)
                {
                    parameters.Add(new("@batch", batchSize));
                }

                var deleted = db.Ado.ExecuteCommand(sql, parameters.ToArray());
                total += deleted;
                if (deleted < batchSize)
                {
                    return total;
                }
            }
        }

        /// <summary>按数据库方言生成分批删除语句；抽出来是为了不连库也能固定各家的写法。</summary>
        internal static string BuildDeleteSql(DbType dbType, string tableSql, string keySql, string predicate)
        {
            return dbType switch
            {
                DbType.MySql => $"DELETE FROM {tableSql} WHERE {predicate} LIMIT @batch",
                DbType.Sqlite => $"DELETE FROM {tableSql} WHERE {keySql} IN (SELECT {keySql} FROM {tableSql} WHERE {predicate} LIMIT @batch)",
                DbType.SqlServer => $"DELETE TOP (@batch) FROM {tableSql} WHERE {predicate}",
                _ => $"DELETE FROM {tableSql} WHERE {predicate}"
            };
        }

        private static bool TableExists(ISqlSugarClient db, string table)
        {
            try
            {
                return db.DbMaintenance.IsAnyTable(table, false);
            }
            catch (Exception)
            {
                // 某些驱动的 IsAnyTable 在库不存在时会抛；清理是尽力而为，别让引擎循环因此中断
                return false;
            }
        }

        private static string Quote(ISqlSugarClient db, string identifier)
        {
            var dbType = db.CurrentConnectionConfig.DbType;
            if (dbType == DbType.SqlServer)
            {
                return "[" + identifier + "]";
            }

            if (dbType == DbType.Oracle)
            {
                return (char)34 + identifier + (char)34;
            }

            return (char)96 + identifier + (char)96;
        }
    }
}
