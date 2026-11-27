using RanScheduler.Core.Log;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask.Plugin
{
    /// <summary>
    /// only for Supervise Task
    /// </summary>
    public class LoggingPlugin : ISupervisionPlugin
    {
        public Task OnTaskStartingAsync(SupervisedTaskBase task)
        {
            LoggerManager.LogSystem(LogLevel.Information,$"Task {task.Name} is starting at {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            return Task.CompletedTask;
        }

        public Task OnTaskCompletedAsync(SupervisedTaskBase task)
        {
            LoggerManager.LogSystem(LogLevel.Information,$"Task {task.Name} completed in {task.ExecutionTime?.TotalMilliseconds}ms");
            return Task.CompletedTask;
        }

        public Task OnTaskFaultedAsync(SupervisedTaskBase task, Exception exception)
        {
            LoggerManager.LogSystem(LogLevel.Information,$"Task {task.Name} failed: {exception.Message}");
            return Task.CompletedTask;
        }

        public Task OnTaskCancelledAsync(SupervisedTaskBase task)
        {
            LoggerManager.LogSystem(LogLevel.Information,$"Task {task.Name} was cancelled");
            return Task.CompletedTask;
        }

        public Task OnTaskTimeoutAsync(SupervisedTaskBase task)
        {
            LoggerManager.LogSystem(LogLevel.Information,$"[System] Task {task.Name} timed out");
            return Task.CompletedTask;
        }
    }
}
