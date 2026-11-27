using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask
{
    /// <summary>
    /// 重试策略
    /// </summary>
    public class RetryPolicy
    {
        public int MaxRetryCount { get; set; } = 3;
        public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(1);
        public Func<Exception, bool> ShouldRetry { get; set; } = ex => true;
        public bool UseExponentialBackoff { get; set; } = false;
        public double BackoffFactor { get; set; } = 2.0;
        public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(5);

        public TimeSpan GetRetryDelay(int attempt)
        {
            if (!UseExponentialBackoff)
                return RetryInterval;

            var delay = TimeSpan.FromTicks((long)(RetryInterval.Ticks * Math.Pow(BackoffFactor, attempt - 1)));
            return delay > MaxBackoff ? MaxBackoff : delay;
        }
    }

    /// <summary>
    /// 监管策略配置
    /// </summary>
    public class SupervisionPolicy
    {
        public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromMinutes(5);
        public int MaxConcurrency { get; set; } = Environment.ProcessorCount;
        public bool EnableDeadlockDetection { get; set; } = true;
        public TimeSpan DeadlockDetectionInterval { get; set; } = TimeSpan.FromMinutes(1);
        public TimeSpan DeadlockThreshold { get; set; } = TimeSpan.FromMinutes(5);
        public bool EnableMetricsCollection { get; set; } = true;
        public long MemoryThresholdBytes { get; set; } = 1024L * 1024 * 1024; // 1GB
        public RetryPolicy DefaultRetryPolicy { get; set; } = new RetryPolicy();
        public bool EnableResourceThrottling { get; set; } = true;
    }

    /// <summary>
    /// 性能指标
    /// </summary>
    public class TaskMetrics
    {
        public int TotalTasks { get; set; }
        public int PendingTasks { get; set; }
        public int RunningTasks { get; set; }
        public int CompletedTasks { get; set; }
        public int FailedTasks { get; set; }
        public int CancelledTasks { get; set; }
        public int TimeoutTasks { get; set; }
        public double AverageExecutionTimeMs { get; set; }
        public double MinExecutionTimeMs { get; set; }
        public double MaxExecutionTimeMs { get; set; }
        public double SuccessRate => TotalTasks > 0 ? (double)CompletedTasks / TotalTasks : 0;
        public DateTime MetricsSince { get; set; }
        public int CurrentConcurrency { get; set; }
    }
}
