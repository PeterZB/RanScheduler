using MySqlConnector;
using Serilog.Core;
using Serilog.Events;
using System.Text.Json;

namespace RanScheduler.SerilogProvider.Sinks;

/// <summary>
/// Serilog MySQL Sink，将日志写入 scheduler_logs 表
/// 支持 System / Job 分类、NodeId 关联、30 天自动清理
/// </summary>
public class MySqlSink : ILogEventSink
{
    private readonly string _connectionString;
    private readonly string _tableName;
    private int _insertCount;
    private int _tableCreated;
    private const int CleanupBatchSize = 100;
    private const int RetentionDays = 30;

    public MySqlSink(string connectionString, string tableName)
    {
        _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        _tableName = tableName ?? throw new ArgumentNullException(nameof(tableName));
        
        // 在后台线程初始化表结构，避免阻塞日志管道
        Task.Run(EnsureTableCreated);
    }

    private void EnsureTableCreated()
    {
        if (Interlocked.CompareExchange(ref _tableCreated, 1, 0) != 0)
            return;

        try
        {
            using var conn = new MySqlConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                CREATE TABLE IF NOT EXISTS `{_tableName}` (
                    `id` BIGINT NOT NULL AUTO_INCREMENT,
                    `timestamp` DATETIME NOT NULL,
                    `level` VARCHAR(20) NOT NULL,
                    `message` TEXT NOT NULL,
                    `exception` TEXT,
                    `node_id` VARCHAR(64),
                    `log_type` VARCHAR(20),
                    `job_id` BIGINT,
                    `properties` TEXT,
                    PRIMARY KEY (`id`),
                    INDEX `idx_{_tableName}_timestamp` (`timestamp`),
                    INDEX `idx_{_tableName}_node_id` (`node_id`),
                    INDEX `idx_{_tableName}_log_type` (`log_type`),
                    INDEX `idx_{_tableName}_job_id` (`job_id`)
                ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MySqlSink] Failed to ensure table exists: {ex.Message}");
        }
    }

    public void Emit(LogEvent logEvent)
    {
        try
        {

            var level = logEvent.Level.ToString();
            var message = logEvent.RenderMessage();
            var exception = logEvent.Exception?.ToString();
            var timestamp = logEvent.Timestamp.UtcDateTime;

            string? nodeId = null;
            string? logType = null;
            long? jobId = null;
            string? propertiesJson = null;

            if (logEvent.Properties.TryGetValue("NodeId", out var nodeIdProp) && nodeIdProp is ScalarValue svNode)
                nodeId = svNode.Value?.ToString();

            if (logEvent.Properties.TryGetValue("LogType", out var logTypeProp) && logTypeProp is ScalarValue svType)
                logType = svType.Value?.ToString();

            if (logEvent.Properties.TryGetValue("JobId", out var jobIdProp) && jobIdProp is ScalarValue svJob && svJob.Value is long jl)
                jobId = jl;

            // 将剩余属性序列化为 JSON
            var extraProps = logEvent.Properties
                .Where(p => p.Key != "NodeId" && p.Key != "LogType" && p.Key != "JobId")
                .ToDictionary(p => p.Key, p => p.Value.ToString());

            if (extraProps.Count > 0)
                propertiesJson = JsonSerializer.Serialize(extraProps);

            using var conn = new MySqlConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                INSERT INTO `{_tableName}` 
                (`timestamp`, `level`, `message`, `exception`, `node_id`, `log_type`, `job_id`, `properties`)
                VALUES (@timestamp, @level, @message, @exception, @node_id, @log_type, @job_id, @properties)";

            cmd.Parameters.AddWithValue("@timestamp", timestamp);
            cmd.Parameters.AddWithValue("@level", level);
            cmd.Parameters.AddWithValue("@message", message ?? "");
            cmd.Parameters.AddWithValue("@exception", (object?)exception ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@node_id", (object?)nodeId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@log_type", (object?)logType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@job_id", (object?)jobId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@properties", (object?)propertiesJson ?? DBNull.Value);

            cmd.ExecuteNonQuery();

            // 每 N 次插入触发一次历史数据清理
            if (Interlocked.Increment(ref _insertCount) % CleanupBatchSize == 0)
            {
                try
                {
                    using var cleanupCmd = conn.CreateCommand();
                    cleanupCmd.CommandText = $@"DELETE FROM `{_tableName}` WHERE `timestamp` < @cutoff";
                    cleanupCmd.Parameters.AddWithValue("@cutoff", DateTime.UtcNow.AddDays(-RetentionDays));
                    cleanupCmd.ExecuteNonQuery();
                }
                catch (Exception cleanupEx)
                {
                    Console.WriteLine($"[MySqlSink] Cleanup failed: {cleanupEx.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            // Sink 中不能抛出异常，否则会破坏日志管道
            Console.WriteLine($"[MySqlSink] Error writing log: {ex.Message}");
        }
    }
}
