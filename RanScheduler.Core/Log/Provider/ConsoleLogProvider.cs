using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Log.Provider
{
    public class ConsoleLogProvider : ILogProvider
    {
        public string ProviderName => "Console";

        public bool IsEnabled(LogLevel level) => true;

        public void Log(LogLevel level, string message, Exception exception = null)
        {
            var color = Console.ForegroundColor;
            Console.ForegroundColor = level switch
            {
                LogLevel.Error or LogLevel.Critical => ConsoleColor.Red,
                LogLevel.Warning => ConsoleColor.Yellow,
                LogLevel.Information => ConsoleColor.Green,
                _ => ConsoleColor.Gray
            };

            Console.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}");
            if (exception != null)
            {
                Console.WriteLine(exception);
            }

            Console.ForegroundColor = color;
        }
    }
}
