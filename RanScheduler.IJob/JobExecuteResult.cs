using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Job
{
    public class JobExecuteResult
    {

        public bool IsSuccess { get; set; }
        public string ExecuteLog { get; set; } = string.Empty;
        public object? ExecuteResult { get; set; }
    }
}
