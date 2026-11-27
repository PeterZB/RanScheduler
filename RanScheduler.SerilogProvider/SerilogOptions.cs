using Serilog;
using RanScheduler.Core.Log;

namespace RanScheduler.SerilogProvider;

/// <summary>
/// Serilog 日志提供程序配置选项
/// </summary>
public class SerilogOptions
{
    /// <summary>
    /// 最小日志级别，默认为 Information
    /// </summary>
    public LogLevel MinimumLevel { get; set; } = LogLevel.Information;

    /// <summary>
    /// 是否输出到控制台，默认为 true
    /// </summary>
    public bool WriteToConsole { get; set; } = true;

    /// <summary>
    /// 日志文件路径，为空则不写入文件
    /// </summary>
    public string? LogFilePath { get; set; }

    /// <summary>
    /// 输出模板，默认为标准格式
    /// </summary>
    public string OutputTemplate { get; set; } = 
        "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// 是否使用 JSON 格式输出，默认为 false
    /// </summary>
    public bool UseJsonFormatter { get; set; } = false;

    /// <summary>
    /// 日志文件滚动间隔，默认为 Daily
    /// </summary>
    public RollingInterval RollingInterval { get; set; } = RollingInterval.Day;

    /// <summary>
    /// 保留的日志文件数量限制，默认为 7
    /// </summary>
    public int? RetainedFileCountLimit { get; set; } = 7;

    /// <summary>
    /// 是否 enrich 线程 ID，默认为 false
    /// </summary>
    public bool EnrichWithThreadId { get; set; } = false;

    /// <summary>
    /// 是否 enrich 进程 ID，默认为 false
    /// </summary>
    public bool EnrichWithProcessId { get; set; } = false;

    /// <summary>
    /// 是否 enrich 机器名，默认为 false
    /// </summary>
    public bool EnrichWithMachineName { get; set; } = false;

    /// <summary>
    /// 是否输出到 MySQL 数据库，默认为 false
    /// </summary>
    public bool WriteToMySql { get; set; } = false;

    /// <summary>
    /// MySQL 连接字符串
    /// </summary>
    public string? MySqlConnectionString { get; set; }

    /// <summary>
    /// MySQL 日志表名，默认为 scheduler_logs
    /// </summary>
    public string MySqlTableName { get; set; } = "scheduler_logs";
}
