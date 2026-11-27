using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask.Collector
{
    /// <summary>
    /// 资源监控器
    /// </summary>
    public class ResourceMonitor
    {
        private readonly long _memoryThreshold;

        public ResourceMonitor(long memoryThreshold)
        {
            _memoryThreshold = memoryThreshold;
        }

        public bool ShouldThrottle()
        {
            var memory = GC.GetTotalMemory(false);
            return memory > _memoryThreshold;
        }

        public void ForceGarbageCollectionIfNeeded()
        {
            if (ShouldThrottle())
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}
