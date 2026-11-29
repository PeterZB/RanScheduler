using RanScheduler.Core.Engine;
using RanScheduler.Core.PlugIn;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace RanScheduler.Core.Log
{
    /// <summary>
    /// 内存日志缓冲区条目（供 Admin gRPC StreamLogs 使用）
    /// </summary>
    public class LogBufferEntry
    {
        /// <summary>
        /// 自增序号，进程内唯一且单调递增。
        /// </summary>
        /// <remarks>
        /// 缓冲区满了会从头部丢，条目的下标因此会滑动：消费方（Admin 的 StreamLogs）只能靠序号判断
        /// "这条我发过没有"，按数量比较会在窗口滑动时漏掉中间的日志。
        /// </remarks>
        public long Sequence { get; set; }

        public DateTime Timestamp { get; set; }
        public LogLevel Level { get; set; }
        public string Message { get; set; } = string.Empty;
        public string NodeId { get; set; } = string.Empty;
        public string LogType { get; set; } = string.Empty;
        public long JobId { get; set; }
        public string? Exception { get; set; }
    }

    public static class LoggerManager
    {
        private static readonly ConcurrentDictionary<string, MethodInfo> _pushPropertyCache = new();
        private static readonly ConcurrentQueue<LogBufferEntry> _logBuffer = new();
        private const int MaxLogBufferSize = 1000;
        private static long _nextSequence = 0;

        public static void Log(LogLevel level, string message, Exception? exception = null)
        {
            foreach (var provider in PluginManager.GetLogProviders())
            {
                if (provider.IsEnabled(level))
                {
                    try
                    {
                        provider.Log(level, message, exception);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Error in {provider.ProviderName}: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// 带自定义属性的日志记录（支持 Serilog LogContext 自动推送）
        /// </summary>
        public static void Log(LogLevel level, string message, Dictionary<string, object>? properties, Exception? exception = null)
        {
            var disposables = new List<IDisposable>();
            try
            {
                foreach (var provider in PluginManager.GetLogProviders())
                {
                    PushPropertiesToProvider(provider, properties, disposables);

                    if (provider.IsEnabled(level))
                    {
                        try
                        {
                            provider.Log(level, message, exception);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"Error in {provider.ProviderName}: {ex.Message}");
                        }
                    }
                }
            }
            finally
            {
                foreach (var d in disposables)
                {
                    try { d.Dispose(); } catch { /* ignore */ }
                }
            }
        }

        /// <summary>
        /// 记录系统级别日志（自动附加 NodeId、LogType=System）
        /// </summary>
        public static void LogSystem(LogLevel level, string message, Exception? exception = null)
        {
            var nodeId = GetNodeId();
            var props = new Dictionary<string, object>
            {
                ["NodeId"] = nodeId,
                ["LogType"] = "System"
            };
            message = EnsureMarker(message, "[System]");
            Log(level, message, props, exception);
            PushToBuffer(level, message, nodeId, "System", 0, exception);
        }

        /// <summary>
        /// 记录任务级别日志（自动附加 NodeId、LogType=Job、JobId）
        /// </summary>
        public static void LogJob(LogLevel level, string message, long jobId, Exception? exception = null)
        {
            var nodeId = GetNodeId();
            var props = new Dictionary<string, object>
            {
                ["NodeId"] = nodeId,
                ["LogType"] = "Job",
                ["JobId"] = jobId
            };
            message = EnsureJobMarker(message);
            Log(level, message, props, exception);
            PushToBuffer(level, message, nodeId, "Job", jobId, exception);
        }

        /// <summary>
        /// 系统日志统一带 <c>[System]</c> 前缀；已经带了的不要重复加。
        /// </summary>
        private static string EnsureMarker(string message, string marker)
        {
            message ??= string.Empty;
            return message.StartsWith(marker, StringComparison.OrdinalIgnoreCase)
                ? message
                : $"{marker} {message}";
        }

        /// <summary>
        /// 任务日志统一带 <c>[Job]</c> 前缀；<c>[JobOutput]</c>/<c>[JobError]</c> 已经是任务标识，保留原样。
        /// </summary>
        private static string EnsureJobMarker(string message)
        {
            message ??= string.Empty;
            return message.StartsWith("[Job]", StringComparison.OrdinalIgnoreCase)
                || message.StartsWith("[JobOutput]", StringComparison.OrdinalIgnoreCase)
                || message.StartsWith("[JobError]", StringComparison.OrdinalIgnoreCase)
                ? message
                : $"[Job] {message}";
        }

        /// <summary>
        /// 获取最近的内存日志条目（供 Admin gRPC StreamLogs 使用）
        /// </summary>
        public static IEnumerable<LogBufferEntry> GetRecentLogs(int count)
        {
            return _logBuffer.Skip(Math.Max(0, _logBuffer.Count - count)).Take(count);
        }

        private static void PushToBuffer(LogLevel level, string message, string nodeId, string logType, long jobId, Exception? exception)
        {
            _logBuffer.Enqueue(new LogBufferEntry
            {
                Sequence = Interlocked.Increment(ref _nextSequence),
                Timestamp = DateTime.UtcNow,
                Level = level,
                Message = message,
                NodeId = nodeId,
                LogType = logType,
                JobId = jobId,
                Exception = exception?.ToString()
            });

            while (_logBuffer.Count > MaxLogBufferSize && _logBuffer.TryDequeue(out _)) { }
        }

        // 便捷方法（无属性）
        public static void Trace(string message) => Log(LogLevel.Trace, message);
        public static void Debug(string message) => Log(LogLevel.Debug, message);
        public static void Info(string message) => Log(LogLevel.Information, message);
        public static void Warn(string message) => Log(LogLevel.Warning, message);
        public static void Error(string message, Exception? ex = null) => Log(LogLevel.Error, message, ex);
        public static void Critical(string message, Exception? ex = null) => Log(LogLevel.Critical, message, ex);

        // 带属性的便捷方法
        public static void Info(string message, Dictionary<string, object>? properties) => Log(LogLevel.Information, message, properties);
        public static void Warn(string message, Dictionary<string, object>? properties) => Log(LogLevel.Warning, message, properties);
        public static void Error(string message, Dictionary<string, object>? properties, Exception? ex = null) => Log(LogLevel.Error, message, properties, ex);
        public static void Debug(string message, Dictionary<string, object>? properties) => Log(LogLevel.Debug, message, properties);

        private static string GetNodeId()
        {
            return string.IsNullOrEmpty(DistributedContext.NodeId) ? "single-node" : DistributedContext.NodeId;
        }

        private static void PushPropertiesToProvider(ILogProvider provider, Dictionary<string, object>? properties, List<IDisposable> disposables)
        {
            if (properties == null || properties.Count == 0) return;
            if (provider.GetType().Name != "SerilogProvider") return;

            var providerType = provider.GetType();
            var cacheKey = providerType.AssemblyQualifiedName!;
            if (!_pushPropertyCache.TryGetValue(cacheKey, out var pushMethod))
            {
                pushMethod = providerType.GetMethod("PushProperty", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(object), typeof(bool) }, null)
                          ?? providerType.GetMethod("PushProperty", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(object) }, null);
                _pushPropertyCache.TryAdd(cacheKey, pushMethod!);
            }

            if (pushMethod == null) return;

            foreach (var kv in properties)
            {
                try
                {
                    var result = pushMethod.Invoke(null, pushMethod.GetParameters().Length == 3
                        ? new object[] { kv.Key, kv.Value, false }
                        : new object[] { kv.Key, kv.Value });

                    if (result is IDisposable d)
                        disposables.Add(d);
                }
                catch
                {
                    // 反射失败时静默忽略，不影响其他 Provider
                }
            }
        }
    }
}
