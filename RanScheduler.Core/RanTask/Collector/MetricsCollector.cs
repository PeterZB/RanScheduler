using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask.Collector
{
    /// <summary>
    /// 指标收集
    /// </summary>
    public class MetricsCollector
    {
        private readonly ConcurrentBag<TimeSpan> _executionTimes;
        private int _totalTasks;
        private int _successfulTasks;
        private readonly DateTime _startTime;

        public MetricsCollector()
        {
            _executionTimes = new ConcurrentBag<TimeSpan>();
            _startTime = DateTime.UtcNow;
        }

        public void RecordTaskStart()
        {
            Interlocked.Increment(ref _totalTasks);
        }

        public void RecordTaskCompletion(bool success)
        {
            if (success)
            {
                Interlocked.Increment(ref _successfulTasks);
            }
        }

        public void RecordExecution(TimeSpan duration)
        {
            _executionTimes.Add(duration);

            // 保持最近记录，避免内存无限增长
            if (_executionTimes.Count > 10000)
            {
                while (_executionTimes.Count > 9000)
                {
                    _executionTimes.TryTake(out _);
                }
            }
        }

        public (int total, int success, double avgMs, double successRate) GetCurrentMetrics()
        {
            var times = _executionTimes.ToArray();
            var avgMs = times.Length > 0 ? times.Average(ts => ts.TotalMilliseconds) : 0;
            var successRate = _totalTasks > 0 ? (double)_successfulTasks / _totalTasks : 0;

            return (_totalTasks, _successfulTasks, avgMs, successRate);
        }
    }
}
