using RanScheduler.Core.Db;
using RanScheduler.Core.Log;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RanScheduler.Core.Db.Migrations
{
    /// <summary>
    /// 启动时把数据库补到当前代码的 schema 版本。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 版本表 <c>schema_migrations</c> 由 CodeFirst 创建；每条迁移执行成功后写入一行。
    /// 已有库（升级前就存在、没有版本表）会在第一次启动时执行幂等的基线迁移 v1 并打戳，
    /// 不会重建数据。
    /// </para>
    /// <para>
    /// **约定**：v1 之后不再靠 CodeFirst 兜底——新增表/列必须追加一条迁移并升版本号，
    /// 否则旧库不会发生变化。
    /// </para>
    /// </remarks>
    public static class SchemaMigrator
    {
        /// <summary>版本表名。</summary>
        public const string TableName = "schema_migrations";

        /// <summary>当前代码里的全部迁移，按版本升序。</summary>
        public static IReadOnlyList<SchemaMigration> Migrations { get; } = new[]
        {
            // v1：现有 CodeFirst 基线。幂等：新库建表、旧库补列，都是它原本的行为。
            new SchemaMigration(1, "baseline-schema", _ => DbInit.InitTables()),

            // v2：任务级执行策略。老库的 RanTimeJob 没有这三列，WebAPI 写入会报 Unknown column。
            new SchemaMigration(2, "job-execution-policies", db =>
            {
                EnsureIntColumn(db, "RanTimeJob", "JobTimeoutSeconds");
                EnsureIntColumn(db, "RanTimeJob", "JobMisfirePolicy");
                EnsureIntColumn(db, "RanTimeJob", "JobConcurrencyPolicy");
            }),

            // v3：执行结果与失败原因。CodeFirst 按字符串默认生成了 varchar(255)，但这两个字段装的是
            // 任务输出和异常栈（几百到几千字符）：写回终态时 MySQL 报
            // "Data too long for column 'execution_result'"，整次 firing 就停在 Executing——
            // 运维看到的现象是"任务一直在跑、执行历史永远不结束"。
            new SchemaMigration(3, "assignment-result-columns", db =>
            {
                WidenToText(db, "job_assignments", "execution_result");
                WidenToText(db, "job_assignments", "assignment_error");
            })
        };

        /// <summary>
        /// 用 <see cref="DbFactory"/> 的当前连接执行迁移；没有配置连接串时返回空。
        /// </summary>
        public static IReadOnlyList<int> MigrateFromFactory()
        {
            using var db = DbFactory.GetClient();
            if (db == null)
            {
                return Array.Empty<int>();
            }

            return Migrate(db);
        }

        /// <summary>
        /// 把文本列放宽到"大文本"。
        /// </summary>
        /// <remarks>
        /// 只对会强制校验长度的库发 ALTER：SQLite 的 VARCHAR(n) 本来就不限长，无需处理；
        /// 表名与列名是代码里的常量，这里不是拼接外部输入。
        /// </remarks>
        private static void WidenToText(ISqlSugarClient db, string table, string column)
        {
            switch (db.CurrentConnectionConfig.DbType)
            {
                case DbType.MySql:
                    db.Ado.ExecuteCommand($"ALTER TABLE `{table}` MODIFY COLUMN `{column}` LONGTEXT NULL");
                    break;
                case DbType.SqlServer:
                    db.Ado.ExecuteCommand($"ALTER TABLE [{table}] ALTER COLUMN [{column}] NVARCHAR(MAX) NULL");
                    break;
                case DbType.PostgreSQL:
                    db.Ado.ExecuteCommand($"ALTER TABLE \"{table}\" ALTER COLUMN \"{column}\" TYPE text");
                    break;
                case DbType.Sqlite:
                    break;
                default:
                    LoggerManager.LogSystem(LogLevel.Warning,
                        $"[Schema] {table}.{column}: 未识别的数据库类型 {db.CurrentConnectionConfig.DbType}，跳过列宽升级");
                    break;
            }
        }

        private static void EnsureIntColumn(ISqlSugarClient db, string table, string column)
        {
            var existing = db.DbMaintenance.GetColumnInfosByTableName(table, false);
            if (existing.Any(c => string.Equals(c.DbColumnName, column, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            db.DbMaintenance.AddColumn(table, new DbColumnInfo
            {
                DbColumnName = column,
                DataType = "int",
                IsNullable = false,
                DefaultValue = "0"
            });
        }

        /// <summary>把库补到当前版本，返回本次应用的版本号。</summary>
        public static IReadOnlyList<int> Migrate(ISqlSugarClient db)
        {
            return Migrate(db, Migrations);
        }

        internal static IReadOnlyList<int> Migrate(ISqlSugarClient db, IReadOnlyList<SchemaMigration> migrations)
        {
            if (db == null)
            {
                throw new ArgumentNullException(nameof(db));
            }

            db.CodeFirst.InitTables(typeof(SchemaMigrationEntity));

            var applied = db.Queryable<SchemaMigrationEntity>()
                .Select(x => x.Version)
                .ToList()
                .Select(version => (int)version)
                .ToHashSet();

            var newlyApplied = new List<int>();

            foreach (var migration in migrations.OrderBy(m => m.Version))
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                migration.Apply(db);

                // 并发启动：另一个节点可能刚写入同一版本；主键冲突视为"已经应用"
                try
                {
                    db.Insertable(new SchemaMigrationEntity
                    {
                        Version = migration.Version,
                        Name = migration.Name,
                        AppliedAt = DateTime.UtcNow
                    }).ExecuteCommand();
                }
                catch (Exception)
                {
                    var exists = db.Queryable<SchemaMigrationEntity>()
                        .Any(x => x.Version == migration.Version);
                    if (!exists)
                    {
                        throw;
                    }
                }

                newlyApplied.Add(migration.Version);
                LoggerManager.LogSystem(LogLevel.Information,
                    $"[Schema] applied migration {migration.Version} ({migration.Name})");
            }

            return newlyApplied;
        }
    }
}
