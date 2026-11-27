using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask.Plugin
{
    public interface ISupervisionPlugin
    {
        Task OnTaskStartingAsync(SupervisedTaskBase task);
        Task OnTaskCompletedAsync(SupervisedTaskBase task);
        Task OnTaskFaultedAsync(SupervisedTaskBase task, Exception exception);
        Task OnTaskCancelledAsync(SupervisedTaskBase task);
        Task OnTaskTimeoutAsync(SupervisedTaskBase task);
    }
}
