using RanScheduler.Core.Log;
using RanScheduler.SerilogProvider.Sinks;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;
using Serilog.Enrichers;

namespace RanScheduler.SerilogProvider;

/// <summary>
/// Serilog 日志提供程序实现
/// </summary>
public class SerilogProvider : ILogProvider, IDisposable
{
    private readonly Serilog.Core.Logger _logger;
    private readonly LogEventLevel _minimumLevel;

    /// <summary>
    /// 获取提供程序名称
    /// </summary>
    public string ProviderName => "Serilog";

    /// <summary>
    /// 向 Serilog LogContext 推送属性，供 LoggerManager 通过反射调用
    /// </summary>
    public static IDisposable PushProperty(string name, object value, bool destructureObjects = false)
    {
        return Serilog.Context.LogContext.PushProperty(name, value, destructureObjects);
    }

    /// <summary>
    /// 创建默认配置的 SerilogProvider
    /// </summary>
    public SerilogProvider() : this(new SerilogOptions())
    {
    }

    /// <summary>
    /// 使用配置选项创建 SerilogProvider
    /// </summary>
    public SerilogProvider(SerilogOptions options)
    {
        _minimumLevel = ConvertLogLevel(options.MinimumLevel);
        
        var loggerConfig = new LoggerConfiguration()
            .MinimumLevel.Is(_minimumLevel)
            .Enrich.FromLogContext();

        // 配置输出
        if (options.WriteToConsole)
        {
            if (options.UseJsonFormatter)
            {
                loggerConfig = loggerConfig.WriteTo.Console(new JsonFormatter());
            }
            else
            {
                loggerConfig = loggerConfig.WriteTo.Console(
                    outputTemplate: options.OutputTemplate);
            }
        }

        // 配置文件输出
        if (!string.IsNullOrEmpty(options.LogFilePath))
        {
            if (options.UseJsonFormatter)
            {
                loggerConfig = loggerConfig.WriteTo.File(
                    new JsonFormatter(),
                    options.LogFilePath,
                    rollingInterval: options.RollingInterval,
                    retainedFileCountLimit: options.RetainedFileCountLimit);
            }
            else
            {
                loggerConfig = loggerConfig.WriteTo.File(
                    options.LogFilePath,
                    outputTemplate: options.OutputTemplate,
                    rollingInterval: options.RollingInterval,
                    retainedFileCountLimit: options.RetainedFileCountLimit);
            }
        }

        // 配置 MySQL 输出
        if (options.WriteToMySql && !string.IsNullOrEmpty(options.MySqlConnectionString))
        {
            loggerConfig = loggerConfig.WriteTo.Sink(
                new MySqlSink(options.MySqlConnectionString, options.MySqlTableName));
        }

        // 添加 enrichers
        if (options.EnrichWithThreadId)
        {
            loggerConfig = loggerConfig.Enrich.WithThreadId();
        }

        if (options.EnrichWithProcessId)
        {
            loggerConfig = loggerConfig.Enrich.WithProcessId();
        }

        if (options.EnrichWithMachineName)
        {
            loggerConfig = loggerConfig.Enrich.WithMachineName();
        }

        _logger = loggerConfig.CreateLogger();
    }

    /// <summary>
    /// 使用已存在的 Serilog Logger 创建 Provider
    /// </summary>
    public SerilogProvider(ILogger logger)
    {
        if (logger is Serilog.Core.Logger serilogLogger)
        {
            _logger = serilogLogger;
            _minimumLevel = LogEventLevel.Debug;
        }
        else
        {
            throw new ArgumentException("Logger must be a Serilog Logger instance", nameof(logger));
        }
    }

    /// <summary>
    /// 检查指定日志级别是否启用
    /// </summary>
    public bool IsEnabled(LogLevel level)
    {
        return ConvertLogLevel(level) >= _minimumLevel;
    }

    /// <summary>
    /// 记录日志
    /// </summary>
    public void Log(LogLevel level, string message, Exception? exception = null)
    {
        var serilogLevel = ConvertLogLevel(level);
        
        if (exception != null)
        {
            _logger.Write(serilogLevel, exception, message);
        }
        else
        {
            _logger.Write(serilogLevel, message);
        }
    }

    /// <summary>
    /// 将 RanScheduler 的 LogLevel 转换为 Serilog 的 LogEventLevel
    /// </summary>
    private static LogEventLevel ConvertLogLevel(LogLevel level)
    {
        return level switch
        {
            LogLevel.Trace => LogEventLevel.Verbose,
            LogLevel.Debug => LogEventLevel.Debug,
            LogLevel.Information => LogEventLevel.Information,
            LogLevel.Warning => LogEventLevel.Warning,
            LogLevel.Error => LogEventLevel.Error,
            LogLevel.Critical => LogEventLevel.Fatal,
            _ => LogEventLevel.Information
        };
    }

    /// <summary>
    /// 释放资源
    /// </summary>
    public void Dispose()
    {
        _logger?.Dispose();
        GC.SuppressFinalize(this);
    }
}
