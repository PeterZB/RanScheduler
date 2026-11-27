using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask.Collector
{
    /// <summary>
    /// 死锁检测器
    /// </summary>
    public class DeadlockDetector
    {
        private readonly ConcurrentDictionary<string, DateTime> _taskStartTimes;
        private readonly TimeSpan _deadlockThreshold;

        public DeadlockDetector(TimeSpan deadlockThreshold)
        {
            _taskStartTimes = new ConcurrentDictionary<string, DateTime>();
            _deadlockThreshold = deadlockThreshold;
        }

        public void MonitorTask(string taskId)
        {
            _taskStartTimes[taskId] = DateTime.UtcNow;
        }

        public void TaskCompleted(string taskId)
        {
            _taskStartTimes.TryRemove(taskId, out _);
        }

        public IEnumerable<string> GetPotentialDeadlocks()
        {
            var threshold = DateTime.UtcNow - _deadlockThreshold;
            return _taskStartTimes
                .Where(x => x.Value < threshold)
                .Select(x => x.Key)
                .ToList();
        }
    }
}
