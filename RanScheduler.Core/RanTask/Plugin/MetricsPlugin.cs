using RanScheduler.Core.RanTask.Collector;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask.Plugin
{
    public class MetricsPlugin : ISupervisionPlugin
    {
        private readonly MetricsCollector _metricsCollector;

        public MetricsPlugin(MetricsCollector metricsCollector)
        {
            _metricsCollector = metricsCollector;
        }

        public Task OnTaskStartingAsync(SupervisedTaskBase task)
        {
            _metricsCollector.RecordTaskStart();
            return Task.CompletedTask;
        }

        public Task OnTaskCompletedAsync(SupervisedTaskBase task)
        {
            if (task.ExecutionTime.HasValue)
            {
                _metricsCollector.RecordExecution(task.ExecutionTime.Value);
            }
            _metricsCollector.RecordTaskCompletion(true);
            return Task.CompletedTask;
        }

        public Task OnTaskFaultedAsync(SupervisedTaskBase task, Exception exception)
        {
            _metricsCollector.RecordTaskCompletion(false);
            return Task.CompletedTask;
        }

        public Task OnTaskCancelledAsync(SupervisedTaskBase task)
        {
            _metricsCollector.RecordTaskCompletion(false);
            return Task.CompletedTask;
        }

        public Task OnTaskTimeoutAsync(SupervisedTaskBase task)
        {
            _metricsCollector.RecordTaskCompletion(false);
            return Task.CompletedTask;
        }
    }
}
