using Dm.util;
using RanScheduler.Core.Log;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Db
{
    public class DbFactory
    {
        public static string ConnectionString = string.Empty;
        public static string DatabaseType = "MySql";

        /// <summary>
        /// 每次调用返回一个新的客户端。
        /// </summary>
        /// <remarks>
        /// 不要改成缓存单个客户端：引擎的调度循环、Worker 执行器与 gRPC 管理面会并发取用，
        /// 而 SqlSugarScope 的"每个异步上下文一份连接"在 gRPC 回调线程上并不成立。
        /// 实测（三节点真机回归，2026-09-17）共享一个 SqlSugarScope 会在
        /// <c>ClusterService.Heartbeat</c> 抛出 <c>Cannot Open when State is Connecting</c>
        /// ——同一轮回归改用每次新建客户端后该异常为 0。
        /// </remarks>
        public static SqlSugarClient GetClient()
        {
            if (ConnectionString.isEmpty()) return null;
            try
            {
                SqlSugarClient db = new SqlSugarClient(GetConnectionConfig(ConnectionString, DatabaseType));
                return db;
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,$"[System] Db Connect Error",ex);
                throw;
            }
        }

        public static ConnectionConfig GetConnectionConfig(string connStr, string dbTypeStr)
        {
            // 与 ConfigValidator 的大小写不敏感校验保持一致：配置写成 "postgresql" 时，
            // 大小写敏感的 switch 会落到 default 静默当成 MySQL 连。
            var normalized = Normalize(dbTypeStr);
            var dbType = DbType.MySql; // default
            switch (normalized)
            {
                case "mysql":
                    dbType = DbType.MySql;
                    break;
                case "sqlserver":
                    dbType = DbType.SqlServer;
                    break;
                case "postgresql":
                    dbType = DbType.PostgreSQL;
                    break;
                case "sqlite":
                    dbType = DbType.Sqlite;
                    break;
                case "oracle":
                    dbType = DbType.Oracle;
                    break;
                default:
                    break;
            }

            var isSqlite = dbType == DbType.Sqlite;

            // 数据库不可达时，"一次连接尝试要等多久"直接决定引擎卡多久：MySQL 默认 15 秒，
            // 期间 rs status / task list 这类走库的 admin 调用全被拖住（实测 8 秒才返回）。
            // 连接串没显式配置时压到 5 秒，让故障尽快暴露而不是让 CLI 干等。
            if (dbType == DbType.MySql
                && connStr.IndexOf("Connection Timeout", StringComparison.OrdinalIgnoreCase) < 0
                && connStr.IndexOf("Connect Timeout", StringComparison.OrdinalIgnoreCase) < 0)
            {
                connStr = connStr.TrimEnd(';') + ";Connection Timeout=5";
            }

            return new ConnectionConfig()
            {
                ConnectionString = connStr,
                DbType = dbType,
                IsAutoCloseConnection = true,
                // 连接池设置
                ConfigureExternalServices = new ConfigureExternalServices
                {
                    //DataInfoCacheService = new RedisCache(),  // 使用Redis缓存

                    // SQLite 的自增主键只接受 INTEGER 关键字：SqlSugar 对 long 型 identity 列生成
                    // "bigint NOT NULL PRIMARY KEY AUTOINCREMENT"，SQLite 报
                    // "AUTOINCREMENT is only allowed on an INTEGER PRIMARY KEY"，
                    // 于是 DbInit.InitTables() 在 Sqlite 上整体建表失败（http_job_configs.config_id、
                    // http_job_auths.auth_id、job_assignments.assignment_id 三列）。
                    // 只在 Sqlite 下改写列型，其余库仍是 bigint，无需迁移。
                    EntityService = (property, column) =>
                    {
                        if (isSqlite && column.IsIdentity)
                        {
                            column.DataType = "integer";
                        }
                    },
                },

                // 性能相关设置
                MoreSettings = new ConnMoreSettings
                {
                    IsAutoRemoveDataCache = true,  // 自动清理缓存
                    DefaultCacheDurationInSeconds = 60,  // 默认缓存时间
                },

                // SQL执行设置
                AopEvents = new AopEvents
                {
                    OnLogExecuting = (sql, pars) =>
                    {
                        if (Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development")
                        {
                            LoggerManager.LogSystem(LogLevel.Trace,$"[System] Executed Sql : {UtilMethods.GetNativeSql(sql, pars)}");
                        }
                    }
                }
            };
        }

        private static string Normalize(string dbTypeStr)
        {
            return (dbTypeStr ?? string.Empty).Trim().ToLowerInvariant();
        }
    }
}
