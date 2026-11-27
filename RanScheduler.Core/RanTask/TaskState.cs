using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.RanTask
{
    public enum TaskState
    {
        Pending,    // 等待执行
        Running,    // 执行中
        Completed,  // 完成
        Faulted,    // 失败
        Cancelled,  // 取消
        Timeout     // 超时
    }
}
