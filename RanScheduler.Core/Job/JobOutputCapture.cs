using RanScheduler.Core.Log;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace RanScheduler.Core.Job
{
    /// <summary>
    /// 捕获 Job 插件在本次执行中写入 Console 的输出。
    /// </summary>
    /// <remarks>
    /// DLL 插件通常用 <see cref="Console.WriteLine(string)"/> 输出执行过程；这些内容默认只进进程
    /// stdout（packaged 引擎下是 node-xx.log），不会经过 <see cref="LoggerManager"/>，因此
    /// <c>rs logs</c> / Admin StreamLogs / 执行历史里都看不到。这里替换一次 Console.Out/Error，
    /// 用 AsyncLocal 把当前执行流的输出归到对应 Job；没有捕获作用域时原样转发，不影响引擎日志。
    ///
    /// 只捕获当前异步执行流：Job 内部 await 出来的子任务会继承 AsyncLocal；手工 new Thread
    /// 不继承，这是已知边界。
    /// </remarks>
    public static class JobOutputCapture
    {
        private const int MaxCaptureChars = 256 * 1024;
        private const string TruncatedMarker = "\n...[job output truncated]...";

        private static readonly object InstallLock = new();
        private static readonly AsyncLocal<CaptureScope?> CurrentScope = new();

        private static bool _installed;
        private static TextWriter? _originalOut;
        private static TextWriter? _originalError;

        /// <summary>
        /// 开始捕获当前异步执行流的 Console 输出。必须 Dispose。
        /// </summary>
        public static CaptureScope Begin(long jobId)
        {
            EnsureInstalled();
            var scope = new CaptureScope(jobId, CurrentScope.Value);
            CurrentScope.Value = scope;
            return scope;
        }

        /// <summary>
        /// 把捕获到的输出逐行写入 Job 日志（Output 用 Information，Error 用 Warning）。
        /// </summary>
        public static void LogCaptured(long jobId, CaptureScope scope)
        {
            if (scope == null)
            {
                return;
            }

            foreach (var line in SplitLines(scope.Output))
            {
                TryLog(LogLevel.Information, $"[JobOutput] {line}", jobId);
            }

            foreach (var line in SplitLines(scope.Error))
            {
                TryLog(LogLevel.Warning, $"[JobError] {line}", jobId);
            }
        }

        private static void TryLog(LogLevel level, string message, long jobId)
        {
            try
            {
                LoggerManager.LogJob(level, message, jobId);
            }
            catch
            {
                // 捕获日志不能反过来把 Job 执行搞失败。
            }
        }

        private static IEnumerable<string> SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                yield break;
            }

            foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Length > 0)
                {
                    yield return line;
                }
            }
        }

        private static void EnsureInstalled()
        {
            if (_installed)
            {
                return;
            }

            lock (InstallLock)
            {
                if (_installed)
                {
                    return;
                }

                _originalOut = Console.Out;
                _originalError = Console.Error;
                Console.SetOut(new CaptureTextWriter(_originalOut, isError: false));
                Console.SetError(new CaptureTextWriter(_originalError, isError: true));
                _installed = true;
            }
        }

        /// <summary>
        /// 捕获窗口；Dispose 时恢复外层作用域。
        /// </summary>
        public sealed class CaptureScope : IDisposable
        {
            private readonly CaptureScope? _previous;
            private readonly StringBuilder _output = new();
            private readonly StringBuilder _error = new();
            private readonly object _sync = new();

            internal CaptureScope(long jobId, CaptureScope? previous)
            {
                JobId = jobId;
                _previous = previous;
            }

            internal long JobId { get; }

            internal bool IsDisposed { get; private set; }

            public string Output => Snapshot(_output);

            public string Error => Snapshot(_error);

            internal void Append(bool isError, string? value)
            {
                if (string.IsNullOrEmpty(value) || IsDisposed)
                {
                    return;
                }

                lock (_sync)
                {
                    var builder = isError ? _error : _output;
                    if (builder.Length >= MaxCaptureChars)
                    {
                        return;
                    }

                    var remaining = MaxCaptureChars - builder.Length;
                    builder.Append(value.Length <= remaining ? value : value.Substring(0, remaining));
                    if (builder.Length >= MaxCaptureChars)
                    {
                        builder.Append(TruncatedMarker);
                    }
                }
            }

            public void Dispose()
            {
                if (IsDisposed)
                {
                    return;
                }

                IsDisposed = true;
                if (ReferenceEquals(CurrentScope.Value, this))
                {
                    CurrentScope.Value = _previous;
                }
            }

            private string Snapshot(StringBuilder builder)
            {
                lock (_sync)
                {
                    return builder.ToString();
                }
            }
        }

        private sealed class CaptureTextWriter : TextWriter
        {
            private readonly TextWriter _fallback;
            private readonly bool _isError;

            public CaptureTextWriter(TextWriter fallback, bool isError)
            {
                _fallback = fallback;
                _isError = isError;
            }

            public override Encoding Encoding => _fallback.Encoding;

            public override void Write(char value)
            {
                var scope = CurrentScope.Value;
                if (scope == null)
                {
                    _fallback.Write(value);
                }
                else
                {
                    scope.Append(_isError, value.ToString());
                }
            }

            public override void Write(string? value)
            {
                var scope = CurrentScope.Value;
                if (scope == null)
                {
                    _fallback.Write(value);
                }
                else
                {
                    scope.Append(_isError, value);
                }
            }

            public override void Write(char[] buffer, int index, int count)
            {
                var scope = CurrentScope.Value;
                if (scope == null)
                {
                    _fallback.Write(buffer, index, count);
                }
                else
                {
                    scope.Append(_isError, new string(buffer, index, count));
                }
            }

            public override void WriteLine(string? value)
            {
                var scope = CurrentScope.Value;
                if (scope == null)
                {
                    _fallback.WriteLine(value);
                }
                else
                {
                    scope.Append(_isError, value);
                    scope.Append(_isError, Environment.NewLine);
                }
            }

            public override void WriteLine()
            {
                var scope = CurrentScope.Value;
                if (scope == null)
                {
                    _fallback.WriteLine();
                }
                else
                {
                    scope.Append(_isError, Environment.NewLine);
                }
            }

            public override void Flush()
            {
                var scope = CurrentScope.Value;
                if (scope == null)
                {
                    _fallback.Flush();
                }
            }
        }
    }
}
