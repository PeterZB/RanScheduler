using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Log
{
    public interface ILogProvider
    {
        void Log(LogLevel level, string message, Exception exception = null);
        bool IsEnabled(LogLevel level);
        string ProviderName { get; }
    }
    public enum LogLevel
    {
        Trace,
        Debug,
        Information,
        Warning,
        Error,
        Critical
    }
}
